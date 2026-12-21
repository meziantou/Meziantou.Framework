using Meziantou.Framework.MsQuic;

namespace Meziantou.Framework.WebTransport.Http3;

// Opens the outbound streams of one type of a connection.
//
// A stream that waits for the peer to allow one more stream stays in MsQuic until the connection ends, even once its handle
// is closed. So at most one stream waits in MsQuic: the other callers wait for their turn. A caller that stops waiting
// leaves this stream for the next one: nothing was sent on it, and it is not associated with a session yet.
#pragma warning disable CA1001 // Types that own disposable fields should be disposable: the semaphore holds no resource, and callers can still wait for it when the connection is disposed
internal sealed class OutboundStreamOpener(MsQuicConnection connection, MsQuicStreamType type)
#pragma warning restore CA1001
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    // The stream that waits in MsQuic. It is only accessed by the owner of the turn.
    private Task<MsQuicStream>? _waitingStream;
    private int _waiterCount;

    public async ValueTask<MsQuicStream> OpenAsync(bool waitUntilAvailable, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _waiterCount) == 0 || !waitUntilAvailable)
        {
            if (TryTakeAvailableStream() is { } availableStream)
                return availableStream;

            try
            {
                // MsQuic answers without waiting for the peer
                return await connection.OpenOutboundStreamAsync(type, waitUntilAvailable: false, CancellationToken.None).ConfigureAwait(false);
            }
            catch (MsQuicException ex) when (waitUntilAvailable && ex.Error is MsQuicError.StreamLimitReached)
            {
            }
        }

        Interlocked.Increment(ref _waiterCount);
        try
        {
            await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_waitingStream is null or { IsFaulted: true } or { IsCanceled: true })
                {
                    _waitingStream = connection.OpenOutboundStreamAsync(type, waitUntilAvailable: true, CancellationToken.None).AsTask();

                    // The error is not observed when no caller waits for the stream anymore
                    _ = _waitingStream.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }

                // When the token is canceled, the stream stays in the field, even if it became available at the same moment
                var stream = await _waitingStream.WaitAsync(cancellationToken).ConfigureAwait(false);
                _waitingStream = null;
                return stream;
            }
            finally
            {
                _turn.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _waiterCount);
        }
    }

    // The stream a caller stopped waiting for, when the peer allowed it since
    private MsQuicStream? TryTakeAvailableStream()
    {
        if (!_turn.Wait(0, CancellationToken.None))
            return null;

        try
        {
            if (_waitingStream is not { IsCompletedSuccessfully: true } waitingStream)
                return null;

            _waitingStream = null;
            return waitingStream.Result;
        }
        finally
        {
            _turn.Release();
        }
    }

    // Releases the stream no caller took. The connection must be closed, so that no caller waits for the peer.
    public async Task ReleaseAsync()
    {
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_waitingStream is { } waitingStream)
            {
                _waitingStream = null;
                var stream = await waitingStream.ConfigureAwait(false);
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is MsQuicException or ObjectDisposedException)
        {
        }
        finally
        {
            _turn.Release();
        }
    }
}
