using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using TestUtilities;

namespace Meziantou.Framework.MsQuic.Tests;

public sealed class MsQuicConnectionTests
{
    [Fact]
    public async Task Example_DatagramsAndStreams()
    {
        QuicTestHelpers.SkipIfServerTriggersFirewallPrompt();
        global::Xunit.Assert.SkipUnless(MsQuicLibrary.IsSupported, "MsQuic is not available: " + MsQuicLibrary.NotSupportedReason);

        #region MsQuic_DatagramsAndStreams
        // A self-signed certificate for the server
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        using var ephemeralCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(10));
        using var certificate = X509CertificateLoader.LoadPkcs12(ephemeralCertificate.Export(X509ContentType.Pkcs12), password: null, X509KeyStorageFlags.Exportable);
        var protocol = new SslApplicationProtocol("example");

        // The server accepts datagrams and echoes them. The callback returns the same options for every connection: the
        // listener creates their TLS configuration once.
        var serverOptions = new MsQuicServerConnectionOptions
        {
            EnableDatagrams = true,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ApplicationProtocols = [protocol],
            },
        };
        var listenerOptions = new MsQuicListenerOptions
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
            ConnectionOptionsCallback = (clientHello, cancellationToken) => ValueTask.FromResult(serverOptions),
        };
        listenerOptions.ApplicationProtocols.Add(protocol);
        await using var listener = await MsQuicListener.ListenAsync(listenerOptions);

        // The client trusts the certificate of the server by its hash
        var serverCertificateHash = certificate.GetCertHash(HashAlgorithmName.SHA256);
        var connectTask = MsQuicConnection.ConnectAsync(new MsQuicClientConnectionOptions
        {
            RemoteEndPoint = listener.LocalEndPoint,
            EnableDatagrams = true,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [protocol],
                TargetHost = "localhost",
                RemoteCertificateValidationCallback = (sender, serverCertificate, chain, errors) =>
                    serverCertificate is not null && serverCertificate.GetCertHash(HashAlgorithmName.SHA256).AsSpan().SequenceEqual(serverCertificateHash),
            },
        });

        await using var serverConnection = await listener.AcceptConnectionAsync();
        await using var client = await connectTask;

        // Datagrams: unreliable, unordered, at most MaxDatagramSendSize bytes
        await client.SendDatagramAsync("ping"u8.ToArray());
        var datagram = await serverConnection.ReceiveDatagramAsync();
        await serverConnection.SendDatagramAsync(datagram);
        var echo = await client.ReceiveDatagramAsync();
        Assert.Equal("ping", Encoding.UTF8.GetString(echo));

        // Streams: reliable and ordered
        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await stream.WriteAsync("hello"u8.ToArray(), completeWrites: true);
        await using var serverStream = await serverConnection.AcceptInboundStreamAsync();
        var received = new byte[5];
        await serverStream.ReadExactlyAsync(received);
        Assert.Equal("hello", Encoding.UTF8.GetString(received));

        await client.CloseAsync(errorCode: 0);
        #endregion
    }

    [Fact]
    public async Task Datagrams_MaxSizeIsReportedAndLargerDatagramsAreRejected()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        await WaitUntilAsync(() => client.IsDatagramSendEnabled);
        Assert.True(client.MaxDatagramSendSize > 1000);

        // Path MTU discovery can raise the maximum between reading it and sending the datagram
        MsQuicException? exception = null;
        for (var attempt = 0; exception is null; attempt++)
        {
            Assert.True(attempt < 10);
            var maxSize = client.MaxDatagramSendSize;
            try
            {
                await client.SendDatagramAsync(new byte[maxSize + 1]);
                Assert.True(client.MaxDatagramSendSize > maxSize);
            }
            catch (MsQuicException ex)
            {
                exception = ex;
            }
        }

        Assert.Equal(MsQuicError.DatagramTooLarge, exception.Error);

        var payload = RandomNumberGenerator.GetBytes(client.MaxDatagramSendSize);
        await client.SendDatagramAsync(payload);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        byte[] received;
        do
        {
            received = await server.ReceiveDatagramAsync(timeout.Token);
        }
        while (!received.AsSpan().SequenceEqual(payload));
    }

    [Fact]
    public async Task Datagrams_EnabledWhenTheConnectionIsEstablished()
    {
        // MsQuic reads the transport parameters of the client before the listener accepts the connection, so the
        // server is not notified of the initial datagram state: it must be known when AcceptConnectionAsync returns
        for (var i = 0; i < 20; i++)
        {
            await using var quic = await LoopbackQuic.StartAsync();
            var (client, server) = await quic.ConnectAsync();
            await using var clientConnection = client;
            await using var serverConnection = server;

            Assert.True(server.IsDatagramSendEnabled);
            Assert.True(server.MaxDatagramSendSize > 1000);
            Assert.True(client.IsDatagramSendEnabled);
            Assert.True(client.MaxDatagramSendSize > 1000);

            await server.SendDatagramAsync("ping"u8.ToArray());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Assert.Equal("ping", Encoding.UTF8.GetString(await client.ReceiveDatagramAsync(timeout.Token)));
        }
    }

    [Fact]
    public async Task Datagrams_NotEnabledByThePeer()
    {
        await using var quic = await LoopbackQuic.StartAsync(options => options.EnableDatagrams = false);
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        Assert.False(client.IsDatagramSendEnabled);
        Assert.Equal(0, client.MaxDatagramSendSize);
        var exception = await Assert.ThrowsAsync<MsQuicException>(() => client.SendDatagramAsync(new byte[10]));
        Assert.Equal(MsQuicError.DatagramsNotEnabled, exception.Error);
    }

    [Fact]
    public async Task BidirectionalStream_LargePayloadIsEchoed()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        var payload = RandomNumberGenerator.GetBytes(4 * 1024 * 1024);
        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        var echoTask = Task.Run(async () =>
        {
            await using var serverStream = await server.AcceptInboundStreamAsync();
            await serverStream.CopyToAsync(serverStream);
            serverStream.CompleteWrites();
            await serverStream.WritesClosed;
        });

        var writeTask = Task.Run(async () =>
        {
            for (var offset = 0; offset < payload.Length; offset += 100_000)
            {
                await stream.WriteAsync(payload.AsMemory(offset, Math.Min(100_000, payload.Length - offset)));
            }

            stream.CompleteWrites();
        });

        using var received = new MemoryStream();
        await stream.CopyToAsync(received).WaitAsync(TimeSpan.FromSeconds(60));
        await writeTask;
        await echoTask;
        Assert.Equal(payload, received.ToArray());
        Assert.Equal(payload.Length, stream.BytesRead);
        Assert.Equal(payload.Length, stream.BytesWritten);
        await stream.ReadsClosed;
    }

    [Fact]
    public async Task UnidirectionalStreams_InBothDirections()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        await using var outbound = await client.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional);
        Assert.False(outbound.CanRead);
        Assert.True(outbound.CanWrite);
        await outbound.WriteAsync("from client"u8.ToArray(), completeWrites: true);

        await using var inbound = await server.AcceptInboundStreamAsync();
        Assert.Equal(MsQuicStreamType.Unidirectional, inbound.Type);
        Assert.Equal(outbound.Id, inbound.Id);
        Assert.False(inbound.CanWrite);
        Assert.Equal("from client", await ReadToEndAsync(inbound));

        await using var serverOutbound = await server.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional);
        await serverOutbound.WriteAsync("from server"u8.ToArray(), completeWrites: true);
        await using var clientInbound = await client.AcceptInboundStreamAsync();
        Assert.Equal(3, clientInbound.Id); // The first server-initiated unidirectional stream (RFC 9000, section 2.1)
        Assert.Equal("from server", await ReadToEndAsync(clientInbound));
    }

    [Fact]
    public async Task Stream_Priority()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        Assert.Equal(0x7FFF, stream.Priority);
        stream.Priority = 0xFFFF;
        Assert.Equal(0xFFFF, stream.Priority);
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.Priority = 0x10000);
    }

    [Fact]
    public async Task Stream_PeerAbortsItsWrites()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await stream.WriteAsync("x"u8.ToArray());
        await using var serverStream = await server.AcceptInboundStreamAsync();
        serverStream.Abort(MsQuicAbortDirection.Write, 42);

        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await stream.ReadAsync(new byte[10]));
        Assert.Equal(MsQuicError.StreamAborted, exception.Error);
        Assert.Equal(42, exception.ApplicationErrorCode);
    }

    [Fact]
    public async Task Stream_PeerStopsReading()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await stream.WriteAsync("x"u8.ToArray());
        await using var serverStream = await server.AcceptInboundStreamAsync();
        serverStream.Abort(MsQuicAbortDirection.Read, 7);

        var exception = await Assert.ThrowsAsync<MsQuicException>(() => stream.WritesClosed.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(MsQuicError.StreamAborted, exception.Error);
        Assert.Equal(7, exception.ApplicationErrorCode);
        await Assert.ThrowsAsync<MsQuicException>(async () => await stream.WriteAsync("y"u8.ToArray()));
    }

    [Fact]
    public async Task Stream_LimitReachedWithoutWaiting()
    {
        await using var quic = await LoopbackQuic.StartAsync(options => options.MaxInboundBidirectionalStreams = 1);
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        await using var first = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional, waitUntilAvailable: false);
        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional, waitUntilAvailable: false));
        Assert.Equal(MsQuicError.StreamLimitReached, exception.Error);
    }

    [Fact]
    public async Task Stream_UnacceptedPeerStreamsCountAgainstTheLimit()
    {
        await using var quic = await LoopbackQuic.StartAsync(options => options.MaxInboundUnidirectionalStreams = 2);
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        // The streams are complete, but the server did not accept them: the peer cannot open more
        for (var i = 0; i < 2; i++)
        {
            await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional, waitUntilAvailable: false);
            await stream.WriteAsync("x"u8.ToArray(), completeWrites: true);
            await stream.WritesClosed.WaitAsync(TimeSpan.FromSeconds(10));
        }

        await Task.Delay(TimeSpan.FromMilliseconds(500));
        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await client.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional, waitUntilAvailable: false));
        Assert.Equal(MsQuicError.StreamLimitReached, exception.Error);

        // Disposing an accepted stream gives the peer a new one
        var accepted = await server.AcceptInboundStreamAsync();
        Assert.Equal("x", await ReadToEndAsync(accepted));
        await accepted.DisposeAsync();
        await using var third = await client.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Stream_DisposeAbortsTheStreamWhenThePeerDoesNotAcknowledgeTheData()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var options = quic.CreateClientOptions();
        options.StreamDisposeTimeout = TimeSpan.FromMilliseconds(500);
        options.DefaultStreamErrorCode = 12;
        var (client, server) = await quic.ConnectAsync(options);
        await using var clientConnection = client;
        await using var serverConnection = server;

        var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await stream.WriteAsync("x"u8.ToArray());
        await using var serverStream = await server.AcceptInboundStreamAsync();

        // The server does not read: once its buffer and the flow control window are full, the data is not acknowledged
        var writeTask = stream.WriteAsync(new byte[16 * 1024 * 1024]).AsTask();
        await stream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        await Task.WhenAny(writeTask);

        var serverException = await Assert.ThrowsAsync<MsQuicException>(async () =>
        {
            var buffer = new byte[64 * 1024];
            while (await serverStream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10)) > 0)
            {
            }
        });
        Assert.Equal(MsQuicError.StreamAborted, serverException.Error);
        Assert.Equal(12, serverException.ApplicationErrorCode);
    }

    [Fact]
    public async Task Stream_SmallReceivesShareTheirSegments()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional);
        for (var i = 0; i < 200; i++)
        {
            await stream.WriteAsync(new[] { (byte)i });
        }

        stream.CompleteWrites();
        await using var serverStream = await server.AcceptInboundStreamAsync();
        using var received = new MemoryStream();
        await serverStream.CopyToAsync(received).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Enumerable.Range(0, 200).Select(i => (byte)i), received.ToArray());
    }

    [Fact]
    public void ReceiveBuffer_SmallAppendsAreCopiedToTheSameSegment()
    {
        var buffer = new MsQuicReceiveBuffer();
        for (var i = 0; i < 1000; i++)
        {
            buffer.Append([(byte)i]);
        }

        Assert.Equal(1000, buffer.Count);
        Assert.Equal(MsQuicReceiveBuffer.MinSegmentSize, buffer.AllocatedBytes);

        var destination = new byte[1000];
        Assert.Equal(600, buffer.Read(destination.AsSpan(0, 600)));
        Assert.Equal(400, buffer.Read(destination.AsSpan(600)));
        Assert.Equal(Enumerable.Range(0, 1000).Select(i => (byte)i), destination);
        Assert.Equal(0, buffer.Count);
        Assert.Equal(0, buffer.AllocatedBytes);
        Assert.Equal(0, buffer.Read(destination));
    }

    [Fact]
    public void ReceiveBuffer_LargeAppendsAreSplitInSegments()
    {
        var buffer = new MsQuicReceiveBuffer();
        var data = RandomNumberGenerator.GetBytes(200_000);
        buffer.Append(data.AsSpan(0, 3));
        buffer.Append(data.AsSpan(3));
        Assert.Equal(data.Length, buffer.Count);
        Assert.True(buffer.AllocatedBytes < data.Length + 2 * MsQuicReceiveBuffer.MaxSegmentSize);

        var destination = new byte[data.Length];
        var read = 0;
        while (read < destination.Length)
        {
            read += buffer.Read(destination.AsSpan(read, Math.Min(10_000, destination.Length - read)));
            Assert.True(buffer.AllocatedBytes < buffer.Count + 2 * MsQuicReceiveBuffer.MaxSegmentSize);
        }

        Assert.Equal(data, destination);
        Assert.Equal(0, buffer.AllocatedBytes);

        buffer.Append(data.AsSpan(0, 10));
        buffer.Clear();
        Assert.Equal(0, buffer.Count);
        Assert.Equal(0, buffer.Read(destination));
    }

    [Fact]
    public async Task Listener_HandshakesInProgressDoNotUseTheBacklog()
    {
        var handshakeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var quic = await LoopbackQuic.StartAsync(configureListener: (listenerOptions, serverOptions) =>
        {
            listenerOptions.ListenBacklog = 1;
            listenerOptions.ConnectionOptionsCallback = async (clientHello, cancellationToken) =>
            {
                if (clientHello.ServerName == "slow")
                {
                    handshakeStarted.TrySetResult();
                    await gate.Task.WaitAsync(cancellationToken);
                }

                return serverOptions;
            };
        });

        var slowOptions = quic.CreateClientOptions();
        slowOptions.ClientAuthenticationOptions.TargetHost = "slow";
        var slowConnectTask = MsQuicConnection.ConnectAsync(slowOptions).AsTask();
        await handshakeStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;
        Assert.Equal("localhost", server.TargetHostName);

        gate.SetResult();
        await using var slowClient = await slowConnectTask.WaitAsync(TimeSpan.FromSeconds(30));
        await using var slowServer = await quic.Listener.AcceptConnectionAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("slow", slowServer.TargetHostName);
    }

    [Fact]
    public async Task Listener_TheOptionsCallbackIsCanceledWhenTheConnectionCloses()
    {
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var quic = await LoopbackQuic.StartAsync(configureListener: (listenerOptions, serverOptions) =>
            listenerOptions.ConnectionOptionsCallback = async (_, cancellationToken) =>
            {
                callbackStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    callbackCanceled.TrySetResult();
                    throw;
                }

                return serverOptions;
            });

        using var cancellation = new CancellationTokenSource();
        var connectTask = MsQuicConnection.ConnectAsync(quic.CreateClientOptions(), cancellation.Token).AsTask();
        await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The client leaves during the handshake
        await cancellation.CancelAsync();
        await Assert.ThrowsAny<OperationCanceledException>(() => connectTask);
        await callbackCanceled.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Listener_TheOptionsCallbackHasATimeLimit(bool observeToken)
    {
        var callbackToken = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var quic = await LoopbackQuic.StartAsync(configureListener: (listenerOptions, serverOptions) =>
        {
            Assert.Equal(TimeSpan.FromSeconds(10), listenerOptions.ConnectionOptionsCallbackTimeout);
            listenerOptions.ConnectionOptionsCallbackTimeout = TimeSpan.FromMilliseconds(500);
            listenerOptions.ConnectionOptionsCallback = async (_, cancellationToken) =>
            {
                callbackToken.TrySetResult(cancellationToken);
                await Task.Delay(Timeout.Infinite, observeToken ? cancellationToken : CancellationToken.None);
                return serverOptions;
            };
        });

        // The client stays connected until the listener closes the connection
        await Assert.ThrowsAsync<MsQuicException>(() => MsQuicConnection.ConnectAsync(quic.CreateClientOptions()).AsTask().WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.True((await callbackToken.Task).IsCancellationRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Listener_TheConnectionIsClosedWhenTheOptionsCallbackDoesNotComplete(bool observeToken)
    {
        using var quic = new FakeMsQuic();
        var options = new MsQuicListenerOptions
        {
            ConnectionOptionsCallbackTimeout = TimeSpan.FromMilliseconds(100),
            ConnectionOptionsCallback = async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.Infinite, observeToken ? cancellationToken : CancellationToken.None);
                throw new InvalidOperationException();
            },
        };
        options.ApplicationProtocols.Add(LoopbackQuic.Protocol);
        await using var listener = new MsQuicListener(quic.Api, options);

        // The client does not close the connection
        var connection = quic.IndicateNewConnection();
        await WaitUntilAsync(() => connection.IsClosed);
        Assert.Empty(quic.Errors);
    }

    [Fact]
    public async Task Listener_TheConnectionIsClosedWhenTheOptionsCallbackBlocks()
    {
        using var quic = new FakeMsQuic();
        using var release = new ManualResetEventSlim();
        var callbackCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new MsQuicListenerOptions
        {
            ConnectionOptionsCallbackTimeout = TimeSpan.FromMilliseconds(100),
            ConnectionOptionsCallback = (_, _) =>
            {
                // The time limit makes the test fail instead of hanging when the callback runs on the thread of MsQuic
                release.Wait(TimeSpan.FromSeconds(20));
                callbackCompleted.SetResult();
                throw new InvalidOperationException();
            },
        };
        options.ApplicationProtocols.Add(LoopbackQuic.Protocol);
        await using var listener = new MsQuicListener(quic.Api, options);

        // Returns while the callback blocks
        var connection = quic.IndicateNewConnection();
        Assert.False(callbackCompleted.Task.IsCompleted);
        await WaitUntilAsync(() => connection.IsClosed);
        Assert.False(callbackCompleted.Task.IsCompleted);

        release.Set();
        await callbackCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(quic.Errors);
    }

    [Fact]
    public async Task Listener_TheConnectionIsClosedWhenTheHandshakeDoesNotComplete()
    {
        using var certificate = LoopbackQuic.CreateCertificate();
        using var quic = new FakeMsQuic { CompleteHandshakes = false };
        var serverOptions = new MsQuicServerConnectionOptions
        {
            HandshakeTimeout = TimeSpan.FromMilliseconds(100),
            ServerAuthenticationOptions = new SslServerAuthenticationOptions { ServerCertificate = certificate },
        };
        var options = new MsQuicListenerOptions { ConnectionOptionsCallback = (_, _) => ValueTask.FromResult(serverOptions) };
        options.ApplicationProtocols.Add(LoopbackQuic.Protocol);
        await using var listener = new MsQuicListener(quic.Api, options);

        // Neither the client nor MsQuic closes the connection
        var connection = quic.IndicateNewConnection();
        await WaitUntilAsync(() => connection.IsClosed);
        Assert.Contains("ConnectionSetConfiguration", quic.Calls);
        Assert.Empty(quic.Errors);
    }

    // The time the callback takes does not count in the handshake timeout, and the timeout can be larger than the maximum
    // of the timers
    [Fact]
    public async Task Listener_TheHandshakeTimeoutStartsWhenTheOptionsAreKnown()
    {
        using var certificate = LoopbackQuic.CreateCertificate();
        using var quic = new FakeMsQuic();
        var serverOptions = new MsQuicServerConnectionOptions
        {
            HandshakeTimeout = TimeSpan.MaxValue,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions { ServerCertificate = certificate },
        };
        CancellationToken callbackToken = default;
        var options = new MsQuicListenerOptions
        {
            ConnectionOptionsCallback = async (_, cancellationToken) =>
            {
                callbackToken = cancellationToken;
                await Task.Yield();
                return serverOptions;
            },
        };
        options.ApplicationProtocols.Add(LoopbackQuic.Protocol);
        await using var listener = new MsQuicListener(quic.Api, options);

        var handle = quic.IndicateNewConnection();
        await using (await listener.AcceptConnectionAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)))
        {
            Assert.False(callbackToken.IsCancellationRequested);
            Assert.False(handle.IsClosed);
        }

        Assert.True(handle.IsClosed);
        Assert.Empty(quic.Errors);
    }

    [Fact]
    public async Task Listener_FullBacklogRefusesTheConnections()
    {
        await using var quic = await LoopbackQuic.StartAsync(configureListener: (listenerOptions, _) => listenerOptions.ListenBacklog = 1);

        await using var queued = await MsQuicConnection.ConnectAsync(quic.CreateClientOptions());
        await WaitUntilAsync(() => quic.Listener.QueuedConnectionCount == 1);

        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await MsQuicConnection.ConnectAsync(quic.CreateClientOptions()));
        Assert.Equal(MsQuicError.ConnectionRefused, exception.Error);

        await using var server = await quic.Listener.AcceptConnectionAsync();
        Assert.Equal(0, quic.Listener.QueuedConnectionCount);
        var (client2, server2) = await quic.ConnectAsync();
        await using var clientConnection2 = client2;
        await using var serverConnection2 = server2;
    }

    [Fact]
    public async Task Listener_TheConfigurationOfTheSameOptionsIsCreatedOnce()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        for (var i = 0; i < 3; i++)
        {
            var (client, server) = await quic.ConnectAsync();
            await client.DisposeAsync();
            await server.DisposeAsync();
        }

        Assert.Equal(1, quic.Listener.CachedConfigurationCount);
    }

    [Fact]
    public async Task Listener_TheConfigurationOfANewOptionsInstanceIsReleased()
    {
        await using var quic = await LoopbackQuic.StartAsync(configureListener: (listenerOptions, serverOptions) =>
            listenerOptions.ConnectionOptionsCallback = (_, _) => ValueTask.FromResult(new MsQuicServerConnectionOptions
            {
                IdleTimeout = serverOptions.IdleTimeout,
                ServerAuthenticationOptions = serverOptions.ServerAuthenticationOptions,
            }));

        await ConnectAndDisposeAsync(quic, count: 5);

        // The configurations are released once their options are collected. The runtime can keep the last completed
        // operation, and so the options of the last connection, alive (seen on .NET 10): the others must be released.
        var timeout = DateTime.UtcNow.AddSeconds(30);
        while (quic.Listener.CachedConfigurationCount > 1)
        {
            if (DateTime.UtcNow > timeout)
            {
                Assert.True(quic.Listener.CachedConfigurationCount <= 1);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(50);
        }

        static async Task ConnectAndDisposeAsync(LoopbackQuic quic, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var (client, server) = await quic.ConnectAsync();
                await client.DisposeAsync();
                await server.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task Close_ThePeerReceivesTheErrorCode()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        await client.CloseAsync(0x1234);
        var reason = await server.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MsQuicError.ConnectionAborted, reason.Error);
        Assert.Equal(0x1234, reason.ApplicationErrorCode);

        var acceptException = await Assert.ThrowsAsync<MsQuicException>(async () => await server.AcceptInboundStreamAsync());
        Assert.Equal(MsQuicError.ConnectionAborted, acceptException.Error);
    }

    [Fact]
    public async Task Connect_RejectedCertificate()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var options = quic.CreateClientOptions();
        options.ClientAuthenticationOptions.RemoteCertificateValidationCallback = (_, _, _, _) => false;

        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await MsQuicConnection.ConnectAsync(options));
        Assert.Equal(MsQuicError.HandshakeFailure, exception.Error);
    }

    [Fact]
    public async Task Connect_UntrustedCertificateWithoutCallback()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var options = quic.CreateClientOptions();
        options.ClientAuthenticationOptions.RemoteCertificateValidationCallback = null;

        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await MsQuicConnection.ConnectAsync(options));
        Assert.Equal(MsQuicError.HandshakeFailure, exception.Error);
    }

    [Fact]
    public async Task Connect_ExposesTheConnectionProperties()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        Assert.Equal(LoopbackQuic.Protocol, client.NegotiatedApplicationProtocol);
        Assert.Equal(LoopbackQuic.Protocol, server.NegotiatedApplicationProtocol);
        Assert.Equal(quic.Listener.LocalEndPoint, client.RemoteEndPoint);
        Assert.Equal(client.LocalEndPoint, server.RemoteEndPoint);
        Assert.Equal("localhost", client.TargetHostName);
        Assert.Equal("localhost", server.TargetHostName);
        Assert.Equal(quic.Certificate.Thumbprint, client.RemoteCertificate?.Thumbprint);
    }

    [Fact]
    public async Task Statistics()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var options = quic.CreateClientOptions();
        options.CongestionControlAlgorithm = MsQuicCongestionControlAlgorithm.Bbr;
        var (client, server) = await quic.ConnectAsync(options);
        await using var clientConnection = client;
        await using var serverConnection = server;

        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional);
        await stream.WriteAsync(new byte[10_000], completeWrites: true);
        await stream.WritesClosed.WaitAsync(TimeSpan.FromSeconds(10));

        var statistics = client.GetStatistics();
        Assert.True(statistics.SmoothedRoundTripTime > TimeSpan.Zero);
        Assert.True(statistics.StreamBytesSent >= 10_000);
        Assert.True(statistics.BytesSent > statistics.StreamBytesSent);
        Assert.True(statistics.PacketsSent > 0);
        Assert.True(statistics.PacketsReceived > 0);
        Assert.True(statistics.PathMtu >= 1200);
        Assert.True(statistics.CongestionWindow > 0);
    }

    [Fact]
    public async Task Connect_InvalidOptions()
    {
        await Assert.ThrowsAsync<ArgumentException>(async () => await MsQuicConnection.ConnectAsync(new MsQuicClientConnectionOptions { RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1) }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await MsQuicConnection.ConnectAsync(new MsQuicClientConnectionOptions
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1),
            MaxInboundBidirectionalStreams = 100_000,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions { ApplicationProtocols = [LoopbackQuic.Protocol] },
        }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await MsQuicConnection.ConnectAsync(new MsQuicClientConnectionOptions
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1),
            StreamDisposeTimeout = TimeSpan.FromSeconds(-2),
            ClientAuthenticationOptions = new SslClientAuthenticationOptions { ApplicationProtocols = [LoopbackQuic.Protocol] },
        }));
    }

    [Fact]
    public void ServerOptions_ClientCertificatesAreRejected()
    {
        using var certificate = LoopbackQuic.CreateCertificate();
        MsQuicServerConnectionOptions CreateOptions(Action<SslServerAuthenticationOptions>? configure = null)
        {
            var authenticationOptions = new SslServerAuthenticationOptions { ServerCertificate = certificate, ApplicationProtocols = [LoopbackQuic.Protocol] };
            configure?.Invoke(authenticationOptions);
            return new MsQuicServerConnectionOptions { ServerAuthenticationOptions = authenticationOptions };
        }

        MsQuicServerConnectionOptions.Validate(CreateOptions());

        var required = Assert.Throws<ArgumentException>(() => MsQuicServerConnectionOptions.Validate(CreateOptions(options => options.ClientCertificateRequired = true)));
        Assert.Contains(nameof(SslServerAuthenticationOptions.ClientCertificateRequired), required.Message, StringComparison.Ordinal);

        var callback = Assert.Throws<ArgumentException>(() => MsQuicServerConnectionOptions.Validate(CreateOptions(options => options.RemoteCertificateValidationCallback = (_, clientCertificate, _, errors) => clientCertificate is not null && errors is SslPolicyErrors.None)));
        Assert.Contains(nameof(SslServerAuthenticationOptions.RemoteCertificateValidationCallback), callback.Message, StringComparison.Ordinal);
    }

    private static async Task<string> ReadToEndAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > timeout)
                throw new TimeoutException();

            await Task.Delay(10);
        }
    }
}
