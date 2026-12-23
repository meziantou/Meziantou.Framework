using System.Threading.Channels;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The body of a response that another thread writes as it reads it (the body of the <c>Response</c> object that a service
/// worker gives to <c>respondWith()</c>, read on the thread of the worker): the chunks are the
/// <see cref="DocumentResource.RemainingContentBytes"/> of the response given to the client. When the client stops reading
/// the body before its end (e.g. the fetch is aborted), <paramref name="cancel"/> is called once, so that the writer stops
/// reading the body. The writer waits while the chunks that the client did not take are <see cref="MaxQueuedBytes"/> bytes or
/// more: <paramref name="resume"/> is called once the client took enough of them.
/// </summary>
internal sealed class FetchBodyChannel(Action cancel, Action resume) : IDiscardableBody
{
    /// <summary>The size of the chunks that the client did not take beyond which the body is not read.</summary>
    internal const int MaxQueuedBytes = 256 * 1024;

    // The size of the chunks in the channel, and whether the writer waits (changed under the lock)
    private readonly Lock _lock = new();
    private long _queuedBytes;
    private bool _paused;

    // The pending read of the client completes on the thread of the writer (it only queues a task of the client): the event
    // loop sees the task of the client while the writer is running, so a host that advances a fake clock when the event
    // loops are idle does not advance it while a chunk is being given to the client
    private readonly Channel<ReadOnlyMemory<byte>> _channel = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true, AllowSynchronousContinuations = true });
    private int _canceled;

    /// <summary>Adds a chunk of the body. Returns false when the writer must wait for the call of the resume callback before it reads the next one.</summary>
    public bool Write(ReadOnlyMemory<byte> chunk)
    {
        // The chunk is counted first: the client may take it before TryWrite returns
        lock (_lock)
        {
            _queuedBytes += chunk.Length;
        }

        if (!_channel.Writer.TryWrite(chunk))
            return true;

        lock (_lock)
        {
            _paused = _queuedBytes >= MaxQueuedBytes;
            return !_paused;
        }
    }

    private void OnChunkTaken(int length)
    {
        lock (_lock)
        {
            _queuedBytes -= length;
            if (!_paused || _queuedBytes >= MaxQueuedBytes)
                return;

            _paused = false;
        }

        resume();
    }

    /// <summary>Ends the body.</summary>
    public void Complete() => _channel.Writer.TryComplete();

    /// <summary>Fails the body (e.g. the stream of the body is errored).</summary>
    public void Fail(Exception exception) => _channel.Writer.TryComplete(exception);

    public async IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        var completed = false;
        try
        {
            await foreach (var chunk in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                OnChunkTaken(chunk.Length);
                yield return chunk;
            }

            completed = true;
        }
        finally
        {
            if (!completed)
            {
                Cancel();
            }
        }
    }

    void IDiscardableBody.Discard() => Cancel();

    /// <summary>Stops the body: the writer stops reading it (the client does not read the rest of the body).</summary>
    public void Cancel()
    {
        if (Interlocked.Exchange(ref _canceled, 1) == 0)
        {
            _channel.Writer.TryComplete();
            cancel();
        }
    }
}
