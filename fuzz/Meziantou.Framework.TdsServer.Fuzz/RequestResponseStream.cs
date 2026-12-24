using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.TdsServer.Fuzz;

/// <summary>
/// The transport of a client that waits for the response of each message before it sends the next one, and before it closes
/// the connection. The server reads the connection while it runs a request, so a client that does not wait would cancel some
/// requests, or not, depending on the timing.
/// </summary>
internal sealed class RequestResponseStream : Stream
{
    private const int HeaderLength = 8;
    private const byte EndOfMessage = 0x01;
    private const byte Ignore = 0x02;

    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(10);

    private readonly ReadOnlyMemory<byte> _input;
    private readonly bool _usesMars;
    private readonly MemoryStream _output;
    private readonly Lock _lock = new();
    private TaskCompletionSource? _responseReceived;
    private int _position;
    private int _messageEnd;
    private int _messageCount;
    private int _expectedResponseCount;
    private int _checkedOutputLength;
    private int _responseCount;

    /// <param name="input">What the client sends.</param>
    /// <param name="usesMars">Whether what follows the login is made of SMP packets, which the client sends without waiting.</param>
    /// <param name="output">Receives what the server sends.</param>
    public RequestResponseStream(ReadOnlyMemory<byte> input, bool usesMars, MemoryStream output)
    {
        _input = input;
        _usesMars = usesMars;
        _output = output;
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
            return 0;

        if (_position == _messageEnd)
        {
            await WaitForResponsesAsync(cancellationToken).ConfigureAwait(false);
            _messageEnd = FindMessageEnd();
        }

        var length = Math.Min(buffer.Length, _messageEnd - _position);
        _input.Slice(_position, length).CopyTo(buffer);
        _position += length;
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
        TaskCompletionSource? responseReceived = null;
        lock (_lock)
        {
            _output.Write(buffer);
            var written = _output.GetBuffer().AsSpan(0, (int)_output.Length);
            while (_checkedOutputLength + HeaderLength <= written.Length)
            {
                var header = written[_checkedOutputLength..];
                var packetLength = BinaryPrimitives.ReadUInt16BigEndian(header[2..]);
                if (packetLength < HeaderLength || packetLength > header.Length)
                    break;

                _checkedOutputLength += packetLength;
                if ((header[1] & EndOfMessage) != 0)
                {
                    _responseCount++;
                    responseReceived = _responseReceived;
                }
            }

            if (responseReceived is not null)
            {
                _responseReceived = null;
            }
        }

        responseReceived?.TrySetResult();
    }

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    private async Task WaitForResponsesAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task responseReceived;
            lock (_lock)
            {
                if (_responseCount >= _expectedResponseCount)
                    return;

                _responseReceived ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                responseReceived = _responseReceived.Task;
            }

            try
            {
                await responseReceived.WaitAsync(ResponseTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                throw new FuzzAssertionException("The server did not answer a message", ex);
            }
        }
    }

    /// <summary>Finds the end of the next message the server answers. What does not have a valid framing is the last one.</summary>
    private int FindMessageEnd()
    {
        if (_usesMars && _messageCount == 2)
            return _input.Length;

        var input = _input.Span;
        var position = _position;
        while (position + HeaderLength <= input.Length)
        {
            var status = input[position + 1];
            var packetLength = BinaryPrimitives.ReadUInt16BigEndian(input[(position + 2)..]);
            if (packetLength < HeaderLength || packetLength > input.Length - position)
                break;

            position += packetLength;

            // The server discards a message the client cancels while sending it, without answering
            if ((status & EndOfMessage) != 0 && (status & Ignore) == 0)
            {
                _messageCount++;
                _expectedResponseCount++;
                return position;
            }
        }

        return input.Length;
    }
}
