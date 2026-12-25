using System.Runtime.CompilerServices;
using Meziantou.Framework.MsQuic.Interop;

namespace Meziantou.Framework.MsQuic.Tests;

// MsQuic aborts the process when it is called with a closed handle, or when a handle is closed during a call: FakeMsQuic
// reports these calls as errors instead.
public sealed class MsQuicHandleTests
{
    // The peer leaves and the stream is disposed during the native call
    [Theory]
    [InlineData("Read", "StreamReceiveSetEnabled")]
    [InlineData("Write", "StreamSend")]
    [InlineData("CompleteWrites", "StreamShutdown")]
    [InlineData("Abort", "StreamShutdown")]
    [InlineData("GetPriority", "GetParam")]
    [InlineData("SetPriority", "SetParam")]
    public async Task Stream_TheHandleIsNotClosedDuringANativeCall(string member, string nativeFunction)
    {
        using var quic = new FakeMsQuic();
        var (connection, _) = await quic.CreateConnectionAsync();
        await using var connectionScope = connection;
        var (stream, handle) = await quic.CreateStreamAsync(connection);
        await using var streamScope = stream;

        // More than the stream buffers: reading resumes the reception
        Assert.InRange(handle.IndicateReceive(new byte[300_000]), 1, 299_999);

        var disposed = DisposeDuringCall(quic, nativeFunction, handle, stream);
        try
        {
            await InvokeAsync(stream, member);
        }
        catch (MsQuicException)
        {
            // The stream closes during the write
        }

        await disposed.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(quic.Errors);
        Assert.True(handle.IsClosed);
    }

    [Theory]
    [InlineData("GetStatistics", "GetParam")]
    [InlineData("SendDatagram", "DatagramSend")]
    [InlineData("Close", "ConnectionShutdown")]
    [InlineData("OpenStream", "StreamOpen")]
    public async Task Connection_TheHandleIsNotClosedDuringANativeCall(string member, string nativeFunction)
    {
        using var quic = new FakeMsQuic();
        var (connection, handle) = await quic.CreateConnectionAsync();
        await using var connectionScope = connection;

        var disposed = DisposeDuringCall(quic, nativeFunction, handle, connection);
        MsQuicStream? stream = null;
        FakeMsQuic.FakeHandle? streamHandle = null;
        switch (member)
        {
            case "GetStatistics":
                _ = connection.GetStatistics();
                break;

            case "SendDatagram":
                await Assert.ThrowsAsync<MsQuicException>(() => connection.SendDatagramAsync(new byte[10]));
                break;

            case "Close":
                await connection.CloseAsync(1);
                break;

            case "OpenStream":
                (stream, streamHandle) = await quic.CreateStreamAsync(connection);
                break;
        }

        await disposed.WaitAsync(TimeSpan.FromSeconds(30));
        if (stream is not null)
        {
            // The connection closes after its streams
            Assert.False(handle.IsClosed);
            streamHandle!.IndicateShutdownComplete();
            await stream.DisposeAsync();
            Assert.True(streamHandle.IsClosed);
        }

        Assert.Empty(quic.Errors);
        Assert.True(handle.IsClosed);
    }

    // The handle closes between the check of the member and its native call
    [Fact]
    public async Task Stream_MembersWithAClosedHandle()
    {
        using var quic = new FakeMsQuic { CloseIndicatesShutdownComplete = false };
        var (connection, connectionHandle) = await quic.CreateConnectionAsync(new MsQuicServerConnectionOptions { StreamDisposeTimeout = TimeSpan.FromMilliseconds(1) });
        var (stream, streamHandle) = await quic.CreateStreamAsync(connection);
        _ = streamHandle.IndicateReceive(new byte[300_000]);

        GetHandle(stream).Dispose();
        Assert.True(streamHandle.IsClosed);
        quic.Calls.Clear();

        Assert.Throws<ObjectDisposedException>(() => stream.Priority);
        Assert.Throws<ObjectDisposedException>(() => stream.Priority = 1);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await stream.WriteAsync(new byte[10]));
        Assert.Equal(10, await stream.ReadAsync(new byte[10]));
        stream.Abort(MsQuicAbortDirection.Read, 1);
        stream.CompleteWrites();
        stream.Abort(MsQuicAbortDirection.Write, 1);

        // The shutdown fails: MsQuic reports no event, so the disposal must not wait for one
        await stream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(quic.Calls);
        Assert.Empty(quic.Errors);
        await connection.DisposeAsync();
        Assert.True(connectionHandle.IsClosed);
    }

    [Fact]
    public async Task Connection_MembersWithAClosedHandle()
    {
        using var quic = new FakeMsQuic { CloseIndicatesShutdownComplete = false };
        var (connection, handle) = await quic.CreateConnectionAsync();
        GetHandle(connection).Dispose();
        Assert.True(handle.IsClosed);
        quic.Calls.Clear();

        Assert.Throws<ObjectDisposedException>(() => connection.GetStatistics());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.SendDatagramAsync(new byte[10]));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await connection.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional));

        // No event completes the task, as the shutdown is not requested
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await connection.CloseAsync(1, new CancellationToken(canceled: true)));

        Assert.Empty(quic.Calls);
        Assert.Empty(quic.Errors);
    }

    // MsQuic calls the callback during the close, which can happen after DisposeAsync returns
    [Fact]
    public async Task Stream_TheContextIsFreedAfterADeferredClose()
    {
        using var quic = new FakeMsQuic { StreamShutdownStatus = MsQuicStatus.OutOfMemory };
        var (connection, connectionHandle) = await quic.CreateConnectionAsync(new MsQuicServerConnectionOptions { StreamDisposeTimeout = TimeSpan.FromMilliseconds(1) });
        var (stream, streamHandle) = await quic.CreateStreamAsync(connection);

        var safeHandle = GetHandle(stream);
        var addedReference = false;
        safeHandle.DangerousAddRef(ref addedReference);
        await stream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(streamHandle.IsClosed);

        safeHandle.DangerousRelease();
        Assert.True(streamHandle.IsClosed);
        Assert.True(streamHandle.IsShutdownComplete);
        Assert.Empty(quic.Errors);

        await connection.DisposeAsync();
        Assert.True(connectionHandle.IsClosed);
        Assert.Empty(quic.Errors);
    }

    // The same race with MsQuic: without the references, this test aborts the process
    [Fact]
    public async Task Stream_DisposeDuringTheCallsAfterThePeerLeft()
    {
        await using var quic = await LoopbackQuic.StartAsync();
        for (var i = 0; i < 20; i++)
        {
            var (client, server) = await quic.ConnectAsync();
            await using var clientConnection = client;
            await using var serverConnection = server;

            var outboundStreams = new List<MsQuicStream>();
            var streams = new List<MsQuicStream>();
            var writes = new List<Task>();
            for (var j = 0; j < 20; j++)
            {
                var outbound = await client.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
                outboundStreams.Add(outbound);
                writes.Add(IgnoreExceptionsAsync(async () => await outbound.WriteAsync(new byte[1])));
                streams.Add(await server.AcceptInboundStreamAsync());
            }

            await Task.WhenAll(writes);
            await client.CloseAsync(1);
            await server.Closed;

            // The streams are shut down, so DisposeAsync closes their handle without waiting
            await Task.WhenAll(streams.SelectMany(stream => new[]
            {
                Task.Run(() =>
                {
                    // Each call shuts the stream down, as it has data that is not read
                    while (stream.CanRead)
                    {
                        stream.Abort(MsQuicAbortDirection.Read, 1);
                    }
                }),
                Task.Run(async () => await stream.DisposeAsync()),
            })).WaitAsync(TimeSpan.FromSeconds(30));

            foreach (var outbound in outboundStreams)
            {
                await outbound.DisposeAsync();
            }
        }
    }

    // The token is canceled between the end of the write and the continuation of WriteAsync
    [Fact]
    public async Task Stream_TokenCanceledAfterTheWriteCompleted()
    {
        using var quic = new FakeMsQuic();
        var (connection, _) = await quic.CreateConnectionAsync();
        await using var connectionScope = connection;
        var (stream, handle) = await quic.CreateStreamAsync(connection);
        await using var streamScope = stream;

        using var cancellation = new CancellationTokenSource();
        quic.OnCall = name =>
        {
            if (name is "StreamSend")
            {
                cancellation.Cancel();
            }
        };
        await stream.WriteAsync(new byte[10], cancellation.Token);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(10, stream.BytesWritten);
        Assert.False(stream.WritesClosed.IsCompleted);
        Assert.DoesNotContain("StreamShutdown", quic.Calls);

        await stream.WriteAsync(new byte[10], CancellationToken.None);
        Assert.Equal(20, stream.BytesWritten);
        handle.IndicateShutdownComplete();
    }

    // The peer aborts the stream, then the token is canceled before WriteAsync returns: the error of the peer is not hidden
    [Fact]
    public async Task Stream_TokenCanceledAfterTheWriteFailed()
    {
        using var quic = new FakeMsQuic { CompleteSends = false };
        var (connection, _) = await quic.CreateConnectionAsync();
        await using var connectionScope = connection;
        var (stream, handle) = await quic.CreateStreamAsync(connection);
        await using var streamScope = stream;

        using var cancellation = new CancellationTokenSource();
        var writeTask = stream.WriteAsync(new byte[10], cancellation.Token).AsTask();
        handle.IndicateStreamEvent(QuicStreamEvent.PeerReceiveAborted);
        await cancellation.CancelAsync();
        handle.IndicateStreamEvent(QuicStreamEvent.SendComplete);

        var exception = await Assert.ThrowsAsync<MsQuicException>(() => writeTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(MsQuicError.StreamAborted, exception.Error);
        Assert.Equal(0, stream.BytesWritten);
        handle.IndicateShutdownComplete();
    }

    // The write waits for SEND_COMPLETE, as MsQuic reads the buffer until then
    [Fact]
    public async Task Stream_CanceledWriteWaitsForMsQuic()
    {
        using var quic = new FakeMsQuic { CompleteSends = false };
        var (connection, _) = await quic.CreateConnectionAsync();
        await using var connectionScope = connection;
        var (stream, handle) = await quic.CreateStreamAsync(connection);
        await using var streamScope = stream;

        using var cancellation = new CancellationTokenSource();
        var writeTask = stream.WriteAsync(new byte[10], cancellation.Token).AsTask();
        await cancellation.CancelAsync();
        await Task.Delay(50);
        Assert.False(writeTask.IsCompleted);

        handle.IndicateStreamEvent(QuicStreamEvent.SendComplete);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writeTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(0, stream.BytesWritten);
        handle.IndicateShutdownComplete();
    }

    // MsQuic returns INVALID_STATE for a connection that is closing, before the event that gives the reason
    [Fact]
    public async Task Connection_OpenStreamWhileTheConnectionIsClosing()
    {
        using var quic = new FakeMsQuic { StreamOpenStatus = MsQuicStatus.InvalidState };
        var (connection, _) = await quic.CreateConnectionAsync();
        await using var connectionScope = connection;

        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await connection.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional));
        Assert.Equal(MsQuicError.OperationAborted, exception.Error);
        Assert.False(connection.Closed.IsCompleted);
    }

    [Fact]
    public async Task Connection_BothSidesCloseAtTheSameTime()
    {
        using var quic = new FakeMsQuic();
        var (connection, handle) = await quic.CreateConnectionAsync();
        await using var connectionScope = connection;
        quic.OnCall = name =>
        {
            if (name is "ConnectionShutdown")
            {
                handle.IndicateConnectionEvent(QuicConnectionEvent.ShutdownInitiatedByPeer);
            }
        };

        await connection.CloseAsync(42);
        var reason = await connection.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MsQuicError.ConnectionAborted, reason.Error);
        Assert.Equal(0, reason.ApplicationErrorCode);
    }

    private static async Task IgnoreExceptionsAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (MsQuicException)
        {
        }
    }

    private static async Task InvokeAsync(MsQuicStream stream, string member)
    {
        switch (member)
        {
            case "Read":
                Assert.Equal(10, await stream.ReadAsync(new byte[10]));
                break;

            case "Write":
                await stream.WriteAsync(new byte[10]);
                break;

            case "CompleteWrites":
                stream.CompleteWrites();
                break;

            case "Abort":
                stream.Abort(MsQuicAbortDirection.Both, 1);
                break;

            case "GetPriority":
                Assert.Equal(0x7FFF, stream.Priority);
                break;

            case "SetPriority":
                stream.Priority = 1;
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(member));
        }
    }

    // During the first call of the function, indicates that the peer left, then disposes the object on another thread
    private static Task DisposeDuringCall(FakeMsQuic quic, string nativeFunction, FakeMsQuic.FakeHandle handle, IAsyncDisposable disposable)
    {
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        quic.OnCall = function =>
        {
            if (function != nativeFunction)
                return;

            quic.OnCall = null;
            handle.IndicateShutdownComplete();
            if (!Task.Run(async () => await disposable.DisposeAsync()).Wait(TimeSpan.FromSeconds(30)))
                throw new TimeoutException("The disposal waits for the native call");

            disposed.SetResult();
        };
        return disposed.Task;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_handle")]
    private static safe extern ref MsQuicSafeHandle GetHandle(MsQuicStream stream);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_handle")]
    private static safe extern ref MsQuicSafeHandle GetHandle(MsQuicConnection connection);
}
