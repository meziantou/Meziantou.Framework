using System.Buffers.Binary;

namespace Meziantou.Framework.TdsServer.Fuzz;

/// <summary>
/// The transport of a client that sends its messages when the fuzz target asks, so a handler can send a message while it
/// runs. The responses are split into messages.
/// </summary>
internal sealed class ScriptedStream : Stream
{
    private const int HeaderLength = 8;
    private const byte EndOfMessage = 0x01;

    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();
    private readonly MemoryStream _output = new();
    private readonly Queue<byte[]> _input = new();
    private readonly List<byte[]> _messages = [];
    private readonly List<byte> _message = [];
    private ReadOnlyMemory<byte> _current;
    private int _checkedOutputLength;
    private bool _isCompleted;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Sends a message to the server.</summary>
    public void Send(byte type, ReadOnlySpan<byte> payload)
    {
        lock (_lock)
        {
            _input.Enqueue(TdsWire.Message(type, payload));
            OnChanged();
        }
    }

    /// <summary>Ends the input: the client stops sending.</summary>
    public void Complete()
    {
        lock (_lock)
        {
            _isCompleted = true;
            OnChanged();
        }
    }

    /// <summary>Waits for the message of the server at <paramref name="index"/>, and returns its payload.</summary>
    public async Task<byte[]> ReadMessageAsync(int index)
    {
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (_messages.Count > index)
                    return _messages[index];

                changed = _changed.Task;
            }

            await changed.WaitAsync(ResponseTimeout).ConfigureAwait(false);
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (_current.IsEmpty)
        {
            Task changed;
            lock (_lock)
            {
                if (_input.TryDequeue(out var next))
                {
                    _current = next;
                    break;
                }

                if (_isCompleted)
                    return 0;

                changed = _changed.Task;
            }

            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        var length = Math.Min(buffer.Length, _current.Length);
        _current[..length].CopyTo(buffer);
        _current = _current[length..];
        return length;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        lock (_lock)
        {
            _output.Write(buffer);
            var written = _output.GetBuffer().AsSpan(0, (int)_output.Length);
            while (written.Length - _checkedOutputLength >= HeaderLength)
            {
                var packet = written[_checkedOutputLength..];
                var packetLength = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
                if (packetLength < HeaderLength || packetLength > packet.Length)
                    break;

                _message.AddRange(packet[HeaderLength..packetLength]);
                if ((packet[1] & EndOfMessage) != 0)
                {
                    _messages.Add([.. _message]);
                    _message.Clear();
                }

                _checkedOutputLength += packetLength;
            }

            OnChanged();
        }
    }

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    private void OnChanged()
    {
        var changed = _changed;
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        changed.TrySetResult();
    }
}
