namespace Meziantou.Framework.Tds.Protocol;

/// <summary>
/// Writes the response of one request, piece by piece. The request writes the response while the connection keeps
/// reading, and the connection can end it at any time, when the client cancels the request or disconnects.
/// </summary>
/// <remarks>
/// The response is only interrupted between two complete tokens: a client parses what it receives until the
/// acknowledgment of its attention, so a truncated row would make it misread the acknowledgment.
/// </remarks>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The fields do not hold unmanaged resources, and a request that ignores its cancellation uses them after the connection ended the response.")]
internal sealed class TdsResponseWriter
{
    private readonly TdsPacketWriter _packetWriter;
    private readonly CancellationToken _writeCancellationToken;
    private readonly SemaphoreSlim _lock = new(1, 1);

    // What is not sent yet. It starts at the start of a packet, and outside of the lock it ends with a complete token.
    private readonly MemoryStream _buffer = new();
    private readonly BinaryWriter _tokenWriter;
    private bool _hasSentPackets;
    private bool _isEnded;

    // Tells the request that the connection ends the response: it does not wait for the client anymore, and writes nothing else
    private readonly TaskCompletionSource _stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _isStopped;
    private Task _currentSend = Task.CompletedTask;
    private bool _keepsUnsentTokens;
    private volatile bool _isBuffered;
    private volatile bool _isStreaming;

    /// <param name="packetWriter">The writer of the session.</param>
    /// <param name="protocol">The protocol negotiated with the client.</param>
    /// <param name="writeCancellationToken">
    /// A token that cancels the packets being written. It is not the token of the request, because a packet cut in the
    /// middle makes the connection unusable.
    /// </param>
    public TdsResponseWriter(TdsPacketWriter packetWriter, TdsClientProtocol protocol, CancellationToken writeCancellationToken)
    {
        _packetWriter = packetWriter;
        Protocol = protocol;
        _writeCancellationToken = writeCancellationToken;
        _tokenWriter = new BinaryWriter(_buffer, Encoding.Unicode, leaveOpen: true);
    }

    public int PayloadSizePerPacket => _packetWriter.PayloadSizePerPacket;

    /// <summary>Gets the protocol negotiated with the client, which determines the layout of the tokens.</summary>
    public TdsClientProtocol Protocol { get; }

    /// <summary>Gets a value indicating whether the whole response is known, so the rest only depends on the client.</summary>
    public bool IsBuffered => _isBuffered;

    /// <summary>Gets or sets a value indicating whether the response is sent while its rows are produced.</summary>
    public bool IsStreaming
    {
        get => _isStreaming;
        set => _isStreaming = value;
    }

    /// <summary>Gets a value indicating whether a packet could not be sent, so the connection is broken. Only valid for the request.</summary>
    public bool IsFaulted { get; private set; }

    /// <summary>Gets a value indicating whether some tokens are not sent yet. Only valid for the request.</summary>
    public bool HasUnsentTokens => _buffer.Length > 0;

    /// <summary>Appends complete tokens to the response. When <paramref name="write"/> throws, nothing is appended.</summary>
    /// <exception cref="OperationCanceledException">The connection ended the response.</exception>
    public async ValueTask AppendAsync<TState>(TState state, Action<BinaryWriter, TState> write)
    {
        await EnterAsync().ConfigureAwait(false);
        try
        {
            var position = _buffer.Position;
            try
            {
                write(_tokenWriter, state);
                _tokenWriter.Flush();
            }
            catch
            {
                _buffer.SetLength(position);
                throw;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Sends the packets that are full.</summary>
    /// <exception cref="OperationCanceledException">The connection ended the response.</exception>
    public ValueTask SendFullPacketsAsync()
    {
        return _buffer.Length < PayloadSizePerPacket ? ValueTask.CompletedTask : SendAsync(onlyFullPackets: true, endOfMessage: false);
    }

    /// <summary>Sends everything appended so far, even when it does not fill a packet.</summary>
    /// <exception cref="OperationCanceledException">The connection ended the response.</exception>
    public ValueTask SendAsync()
    {
        return SendAsync(onlyFullPackets: false, endOfMessage: false);
    }

    /// <summary>Sends everything appended so far, and ends the response.</summary>
    /// <exception cref="OperationCanceledException">The connection ended the response.</exception>
    public ValueTask CompleteAsync()
    {
        return SendAsync(onlyFullPackets: false, endOfMessage: true);
    }

    /// <summary>Sends a whole response, which can be interrupted at the given positions.</summary>
    /// <exception cref="OperationCanceledException">The connection ended the response.</exception>
    public async Task SendBufferedAsync(byte[] response, List<int> rowEnds)
    {
        _isBuffered = true;
        var start = 0;
        foreach (var end in (IEnumerable<int>)[.. rowEnds, response.Length])
        {
            await AppendAsync(response.AsMemory(start..end), (writer, tokens) => writer.Write(tokens.Span)).ConfigureAwait(false);
            await SendFullPacketsAsync().ConfigureAwait(false);
            start = end;
        }

        await CompleteAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Appends the whole response of a transaction manager request. Once it completes, the client gets the response even when
    /// it cancels the request, as it would not know the state of the transaction otherwise.
    /// </summary>
    /// <exception cref="OperationCanceledException">The connection ended the response.</exception>
    public async ValueTask AppendTransactionResponseAsync(byte[] response)
    {
        await EnterAsync().ConfigureAwait(false);
        _isBuffered = true;
        _keepsUnsentTokens = true;
        _buffer.Write(response);
        _lock.Release();
    }

    /// <summary>
    /// Acknowledges an attention and ends the response, once the packet being written is sent. When the response already
    /// ended, the acknowledgment is a message of its own.
    /// </summary>
    public async ValueTask EndWithAttentionAsync()
    {
        await StopRequestAsync().ConfigureAwait(false);
        await _currentSend.ConfigureAwait(false);
        if ((!_hasSentPackets && !_keepsUnsentTokens) || _isEnded)
        {
            _buffer.SetLength(0);
        }

        TdsResponseSerializer.WriteAttentionAcknowledgment(_tokenWriter, Protocol);
        _tokenWriter.Flush();
        await SendBufferAsync(onlyFullPackets: false, endOfMessage: true).ConfigureAwait(false);
    }

    /// <summary>Ends the response without sending anything. No packet is being written once it completes.</summary>
    public async ValueTask AbortAsync()
    {
        await StopRequestAsync().ConfigureAwait(false);
        await _currentSend.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>
    /// Takes the response from the request, which can only fail to write from then on. The packets that it was sending are left
    /// to the caller, which does not hold the lock while it waits for them: the client may never read them, and what waits for
    /// the canceled request, such as the end of its transaction, must not depend on the client.
    /// </summary>
    private async ValueTask StopRequestAsync()
    {
        _stopping.TrySetResult();
        await _lock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        _isStopped = true;
        _lock.Release();
    }

    private async ValueTask SendAsync(bool onlyFullPackets, bool endOfMessage)
    {
        await EnterAsync().ConfigureAwait(false);
        try
        {
            var send = _currentSend = SendBufferAsync(onlyFullPackets, endOfMessage).AsTask();
            if (!send.IsCompleted && await Task.WhenAny(send, _stopping.Task).ConfigureAwait(false) != send)
            {
                throw CreateStoppedException();
            }

            await send.ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async ValueTask EnterAsync()
    {
        await _lock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        if (_isStopped || _isEnded)
        {
            _lock.Release();
            throw CreateStoppedException();
        }
    }

    private static OperationCanceledException CreateStoppedException() => new("The response ended because the request was canceled.");

    private async ValueTask SendBufferAsync(bool onlyFullPackets, bool endOfMessage)
    {
        var length = (int)_buffer.Length;
        var count = onlyFullPackets ? length - (length % PayloadSizePerPacket) : length;
        if (count == 0 && !endOfMessage)
        {
            return;
        }

        // Set first: when the write fails, the client may have received a part of it
        _hasSentPackets = true;
        var buffer = _buffer.GetBuffer();
        try
        {
            await _packetWriter.WriteAsync(TdsPacketType.TabularResult, buffer.AsMemory(0, count), endOfMessage, _writeCancellationToken).ConfigureAwait(false);
        }
        catch
        {
            IsFaulted = true;
            throw;
        }

        buffer.AsSpan(count, length - count).CopyTo(buffer);
        _buffer.SetLength(length - count);
        _buffer.Position = length - count;
        _isEnded = endOfMessage;
    }
}
