using System.Net;
using System.Net.Security;
using System.Net.Sockets;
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
    public async Task Stream_KeepsAtMostTheReceiveBufferSize()
    {
        const int BufferSize = 5000;
        await using var quic = await LoopbackQuic.StartAsync(options => options.MaxStreamReceiveBufferSize = BufferSize);
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        var data = RandomNumberGenerator.GetBytes(200_000);
        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional);
        var writeTask = stream.WriteAsync(data, completeWrites: true).AsTask();
        await using var serverStream = await server.AcceptInboundStreamAsync();
        await WaitUntilAsync(() => serverStream.BufferedBytes >= BufferSize);
        Assert.Equal(BufferSize, serverStream.BufferedBytes);

        var received = new MemoryStream();
        var buffer = new byte[700];
        int read;
        while ((read = await serverStream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10))) > 0)
        {
            received.Write(buffer, 0, read);
            Assert.True(serverStream.BufferedBytes <= BufferSize);
        }

        await writeTask;
        Assert.Equal(data, received.ToArray());
    }

    [Fact]
    public async Task Connection_KeepsAtMostTheReceiveBufferSize()
    {
        const int StreamCount = 12;
        const int StreamSize = 40_000;
        const int ConnectionSize = 100_000;
        const int DataSize = 60_000;
        await using var quic = await LoopbackQuic.StartAsync(options =>
        {
            options.MaxStreamReceiveBufferSize = StreamSize;
            options.MaxConnectionReceiveBufferSize = ConnectionSize;
        });
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;

        var data = RandomNumberGenerator.GetBytes(DataSize);
        var streams = new List<MsQuicStream>();
        var serverStreams = new List<MsQuicStream>();
        var writeTasks = new List<Task>();
        for (var i = 0; i < StreamCount; i++)
        {
            var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional);
            streams.Add(stream);
            writeTasks.Add(stream.WriteAsync(data, completeWrites: true).AsTask());
            serverStreams.Add(await server.AcceptInboundStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        }

        // Each stream gets data, and the connection does not keep more than its limit and a block for each stream
        await WaitUntilAsync(() => server.BufferedBytes >= ConnectionSize && serverStreams.TrueForAll(stream => stream.BufferedBytes > 0));
        Assert.True(server.BufferedBytes <= ConnectionSize + (StreamCount * MsQuicReceiveBudget.MinStreamBytes), $"The connection keeps {server.BufferedBytes} bytes");
        Assert.Equal(server.BufferedBytes, serverStreams.Sum(stream => (long)stream.BufferedBytes));

        // The last stream is read to its end while the application does not read the other ones
        await ReadToEndAsync(serverStreams[^1]);

        // The data of a stream that is disposed or aborted does not count anymore
        await serverStreams[0].DisposeAsync();
        serverStreams[1].Abort(MsQuicAbortDirection.Read, 1);
        foreach (var stream in serverStreams[2..^1])
        {
            await ReadToEndAsync(stream);
        }

        Assert.Equal(0, server.BufferedBytes);
        await Task.WhenAll(writeTasks[2..]).WaitAsync(TimeSpan.FromSeconds(10));
        foreach (var stream in serverStreams.Concat(streams))
        {
            await stream.DisposeAsync();
        }

        async Task ReadToEndAsync(MsQuicStream stream)
        {
            using var received = new MemoryStream();
            await stream.CopyToAsync(received).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(data, received.ToArray());
        }
    }

    [Fact]
    public void ReceiveBudget_StreamWithoutDataAlwaysGetsABlock()
    {
        var budget = new MsQuicReceiveBudget(10_000);
        Assert.Equal(9000, budget.Reserve(9000, streamBytes: 0));
        Assert.Equal(1000, budget.Reserve(5000, streamBytes: 9000));
        Assert.Equal(0, budget.Reserve(5000, streamBytes: 1));
        Assert.Equal(MsQuicReceiveBudget.MinStreamBytes, budget.Reserve(5000, streamBytes: 0));
        Assert.Equal(10, budget.Reserve(10, streamBytes: 0));
        Assert.Equal(10_010 + MsQuicReceiveBudget.MinStreamBytes, budget.ReservedBytes);

        budget.Release(9010 + MsQuicReceiveBudget.MinStreamBytes);
        Assert.Equal(1000, budget.ReservedBytes);
        Assert.Equal(9000, budget.Reserve(20_000, streamBytes: 1));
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
    public async Task Write_TokenAlreadyCanceled()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;
        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await stream.WriteAsync("x"u8.ToArray());
        await using var serverStream = await server.AcceptInboundStreamAsync();
        await serverStream.ReadExactlyAsync(new byte[1]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.WriteAsync(new byte[1000], completeWrites: true, new CancellationToken(canceled: true)));
        Assert.Equal(1, stream.BytesWritten);
        await Assert.ThrowsAsync<MsQuicException>(() => stream.WritesClosed);

        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await serverStream.ReadAsync(new byte[10]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(MsQuicError.StreamAborted, exception.Error);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("abort")]
    [InlineData("peer stops reading")]
    [InlineData("peer closes the connection")]
    public async Task Write_AbortedWhilePending(string action)
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;
        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await stream.WriteAsync("x"u8.ToArray());
        await using var serverStream = await server.AcceptInboundStreamAsync();

        // The server does not read, so the flow control blocks one of the writes
        using var cancellation = new CancellationTokenSource();
        long completedBytes = 1;
        Task pendingWrite;
        while (true)
        {
            pendingWrite = stream.WriteAsync(new byte[1024 * 1024], cancellation.Token).AsTask();
            if (await Task.WhenAny(pendingWrite, Task.Delay(300, CancellationToken.None)) != pendingWrite)
                break;

            await pendingWrite;
            completedBytes += 1024 * 1024;
        }

        switch (action)
        {
            case "cancel":
                await cancellation.CancelAsync();
                break;
            case "abort":
                stream.Abort(MsQuicAbortDirection.Write, 5);
                break;
            case "peer stops reading":
                serverStream.Abort(MsQuicAbortDirection.Read, 7);
                break;
            case "peer closes the connection":
                await server.CloseAsync(99);
                await stream.WritesClosed.ContinueWith(_ => { }, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                await cancellation.CancelAsync();
                break;
        }

        var exception = await Record.ExceptionAsync(() => pendingWrite.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Equal(completedBytes, stream.BytesWritten);
        if (action is "cancel")
        {
            Assert.IsAssignableTo<OperationCanceledException>(exception);
            return;
        }

        var quicException = Assert.IsType<MsQuicException>(exception);
        var (expectedError, expectedCode) = action switch
        {
            "abort" => (MsQuicError.OperationAborted, (long?)null),
            "peer stops reading" => (MsQuicError.StreamAborted, 7),
            _ => (MsQuicError.ConnectionAborted, 99),
        };
        Assert.Equal(expectedError, quicException.Error);
        Assert.Equal(expectedCode, quicException.ApplicationErrorCode);
    }

    [Fact]
    public async Task OpenStream_CanceledWhileThePeerAllowsNoStream()
    {
        await using var quic = await LoopbackQuic.StartAsync(options => options.MaxInboundBidirectionalStreams = 1);
        var options = quic.CreateClientOptions();
        options.StreamDisposeTimeout = Timeout.InfiniteTimeSpan;
        options.DefaultStreamErrorCode = 12;
        var (client, server) = await quic.ConnectAsync(options);
        await using var clientConnection = client;
        await using var serverConnection = server;
        var first = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await first.WriteAsync("x"u8.ToArray(), completeWrites: true);
        var firstReceived = await server.AcceptInboundStreamAsync();

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional, cancellation.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None));

        // The server allows one more stream. The identifier of the canceled stream is used: the server sees it as aborted.
        Assert.Equal("x", await ReadToEndAsync(firstReceived));
        firstReceived.CompleteWrites();
        await firstReceived.DisposeAsync();
        await first.DisposeAsync();
        await using var canceled = await server.AcceptInboundStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(4, canceled.Id);
        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await canceled.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(MsQuicError.StreamAborted, exception.Error);
        Assert.Equal(12, exception.ApplicationErrorCode);
    }

    [Fact]
    public async Task OpenStream_TokenAlreadyCanceled()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        var (client, server) = await quic.ConnectAsync();
        await using var clientConnection = client;
        await using var serverConnection = server;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional, new CancellationToken(canceled: true)));

        // The canceled call used no stream identifier
        await using var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await stream.WriteAsync("x"u8.ToArray());
        await using var received = await server.AcceptInboundStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, received.Id);
        Assert.Equal(stream.Id, received.Id);
    }

    [Fact]
    public async Task OpenStream_WhileTheConnectionIsClosing()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        for (var i = 0; i < 50; i++)
        {
            var (client, server) = await quic.ConnectAsync();
            await using var clientConnection = client;
            await using var serverConnection = server;
            var closeTask = client.CloseAsync(42).AsTask();
            while (true)
            {
                var exception = await Record.ExceptionAsync(async () => await (await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional)).DisposeAsync());
                if (exception is null)
                    continue;

                Assert.Equal(MsQuicError.OperationAborted, Assert.IsType<MsQuicException>(exception).Error);
                break;
            }

            await closeTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Stream_DisposeEndsThePendingReadWhenThePeerDoesNotAnswer()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        await using var relay = new UdpRelay(quic.Listener.LocalEndPoint);
        var options = quic.CreateClientOptions();
        options.RemoteEndPoint = relay.EndPoint;
        options.StreamDisposeTimeout = TimeSpan.FromSeconds(4);
        var (client, server) = await quic.ConnectAsync(options);
        await using var clientConnection = client;
        await using var serverConnection = server;
        var stream = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await stream.WriteAsync("x"u8.ToArray());

        var readTask = stream.ReadAsync(new byte[10]).AsTask();
        relay.Stop();
        var disposeTask = stream.DisposeAsync().AsTask();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => readTask.WaitAsync(TimeSpan.FromSeconds(2)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => stream.ReadsClosed.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(disposeTask.IsCompleted);
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Listener_DisposeStopsWhenACallbackOfTheTokenThrows()
    {
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var quic = await LoopbackQuic.StartAsync(configureListener: (listenerOptions, serverOptions) =>
            listenerOptions.ConnectionOptionsCallback = async (_, cancellationToken) =>
            {
                cancellationToken.Register(() => throw new InvalidOperationException());
                callbackStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return serverOptions;
            });

        var connectTask = MsQuicConnection.ConnectAsync(quic.CreateClientOptions()).AsTask();
        await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await quic.Listener.DisposeAsync();
        await Assert.ThrowsAsync<MsQuicException>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(20)));

        // MsQuic releases the port once the connection is closed, just after the disposal
        await WaitUntilAsync(() =>
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Bind(quic.Listener.LocalEndPoint);
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        });

        var options = new MsQuicListenerOptions { ListenEndPoint = quic.Listener.LocalEndPoint, ConnectionOptionsCallback = (_, _) => throw new InvalidOperationException() };
        options.ApplicationProtocols.Add(LoopbackQuic.Protocol);
        await using var listener = await MsQuicListener.ListenAsync(options);
        Assert.Equal(quic.Listener.LocalEndPoint, listener.LocalEndPoint);
    }

    // The callback does not run on the thread of MsQuic, which reports that the client left
    [Fact]
    public async Task Listener_TheTokenOfABlockingOptionsCallbackIsCanceledWhenTheClientLeaves()
    {
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackReleased = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var quic = await LoopbackQuic.StartAsync(configureListener: (listenerOptions, _) =>
        {
            listenerOptions.ConnectionOptionsCallbackTimeout = TimeSpan.FromMinutes(1);
            listenerOptions.ConnectionOptionsCallback = (_, cancellationToken) =>
            {
                callbackStarted.TrySetResult();
                callbackReleased.TrySetResult(cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)));
                throw new InvalidOperationException();
            };
        });

        using var cancellation = new CancellationTokenSource();
        var connectTask = MsQuicConnection.ConnectAsync(quic.CreateClientOptions(), cancellation.Token).AsTask();
        await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connectTask);
        Assert.True(await callbackReleased.Task.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    // Creating a configuration loads a certificate: it does not delay the connections that use other options
    [Fact]
    public async Task Listener_ConfigurationsAreCreatedAtTheSameTime()
    {
        using var certificate = LoopbackQuic.CreateCertificate();
        using var quic = new FakeMsQuic();
        using var barrier = new Barrier(participantCount: 2);
        var metInCreation = 0;
        quic.OnCall = name =>
        {
            if (name is "ConfigurationLoadCredential" && barrier.SignalAndWait(TimeSpan.FromSeconds(10)))
            {
                Interlocked.Increment(ref metInCreation);
            }
        };
        var options = new MsQuicListenerOptions
        {
            ConnectionOptionsCallback = (_, _) => ValueTask.FromResult(new MsQuicServerConnectionOptions
            {
                ServerAuthenticationOptions = new SslServerAuthenticationOptions { ServerCertificate = certificate },
            }),
        };
        options.ApplicationProtocols.Add(LoopbackQuic.Protocol);
        await using var listener = new MsQuicListener(quic.Api, options);
        quic.IndicateNewConnection();
        quic.IndicateNewConnection();
        await using var first = await listener.AcceptConnectionAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        await using var second = await listener.AcceptConnectionAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, metInCreation);
        Assert.Empty(quic.Errors);
    }

    // The configuration is released when the listener is disposed while it is created
    [Fact]
    public async Task Listener_DisposedWhileAConfigurationIsCreated()
    {
        using var certificate = LoopbackQuic.CreateCertificate();
        using var quic = new FakeMsQuic();
        using var release = new ManualResetEventSlim();
        var creationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        quic.OnCall = name =>
        {
            if (name is "ConfigurationLoadCredential")
            {
                creationStarted.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(20));
            }
        };
        var serverOptions = new MsQuicServerConnectionOptions { ServerAuthenticationOptions = new SslServerAuthenticationOptions { ServerCertificate = certificate } };
        var options = new MsQuicListenerOptions { ConnectionOptionsCallback = (_, _) => ValueTask.FromResult(serverOptions) };
        options.ApplicationProtocols.Add(LoopbackQuic.Protocol);
        await using var listener = new MsQuicListener(quic.Api, options);
        var connection = quic.IndicateNewConnection();
        await creationStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await listener.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        release.Set();
        await WaitUntilAsync(() => connection.IsClosed && quic.OpenConfigurationCount == 0);
        Assert.DoesNotContain("ConnectionSetConfiguration", quic.Calls);
        Assert.Empty(quic.Errors);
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

    [Theory]
    [InlineData("localhost", SslPolicyErrors.None)]
    [InlineData(null, SslPolicyErrors.None)] // The address of the server, which the certificate also has
    [InlineData("other.example", SslPolicyErrors.RemoteCertificateNameMismatch)]
    [InlineData("", SslPolicyErrors.RemoteCertificateNameMismatch)]
    public async Task Connect_TrustedCertificateMustMatchTheTargetHost(string? targetHost, SslPolicyErrors expectedErrors)
    {
        await using var quic = await LoopbackQuic.StartAsync();

        MsQuicClientConnectionOptions CreateOptions(RemoteCertificateValidationCallback? callback)
        {
            var options = quic.CreateClientOptions();
            options.ClientAuthenticationOptions.TargetHost = targetHost;
            options.ClientAuthenticationOptions.RemoteCertificateValidationCallback = callback;
            options.ClientAuthenticationOptions.CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck,
                CustomTrustStore = { quic.Certificate },
            };
            return options;
        }

        // The callback gets the errors, and can accept the certificate
        SslPolicyErrors? errors = null;
        var (client, server) = await quic.ConnectAsync(CreateOptions((_, certificate, _, policyErrors) =>
        {
            errors = policyErrors;
            return certificate?.GetCertHashString() == quic.Certificate.GetCertHashString();
        }));
        await client.DisposeAsync();
        await server.DisposeAsync();
        Assert.Equal(expectedErrors, errors);

        if (expectedErrors is SslPolicyErrors.None)
        {
            (client, server) = await quic.ConnectAsync(CreateOptions(callback: null));
            await client.DisposeAsync();
            await server.DisposeAsync();
        }
        else
        {
            var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await MsQuicConnection.ConnectAsync(CreateOptions(callback: null)));
            Assert.Equal(MsQuicError.HandshakeFailure, exception.Error);
        }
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
        await Assert.ThrowsAsync<ArgumentException>(async () => await MsQuicConnection.ConnectAsync(new MsQuicClientConnectionOptions
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1),
            MaxStreamReceiveBufferSize = 4095,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions { ApplicationProtocols = [LoopbackQuic.Protocol] },
        }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await MsQuicConnection.ConnectAsync(new MsQuicClientConnectionOptions
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1),
            MaxConnectionReceiveBufferSize = 4095,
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
