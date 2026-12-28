using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Reads the frames of a stream multiplexed by the Docker daemon: each payload is prefixed by an 8-byte header whose first byte is the stream and whose last four bytes are the big-endian payload length.</summary>
/// <remarks>
/// The payload buffer is pooled and reused for every frame, so <see cref="CurrentPayload"/> is valid until the next call to <see cref="ReadFrameAsync"/>.
/// A header can announce 2 GB, so a payload longer than the buffer can become is read in several parts.
/// </remarks>
internal sealed class DockerMultiplexedStreamReader : IDisposable
{
    private const int HeaderLength = 8;
    private const int InitialPayloadCapacity = 4096;

    /// <summary>The daemon sends frames of 32 KB at most.</summary>
    private const int MaxPayloadPartLength = 1024 * 1024;

    // An error is a message: more than this is not one
    private const int MaxErrorLength = 64 * 1024;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The caller owns the stream.")]
    private readonly Stream _stream;
    private readonly byte[] _header = new byte[HeaderLength];
    private byte[] _payload = ArrayPool<byte>.Shared.Rent(InitialPayloadCapacity);
    private int _payloadLength;
    private int _remainingPayloadLength;

    public DockerMultiplexedStreamReader(Stream stream) => _stream = stream;

    /// <summary>Gets the stream the current frame was written to.</summary>
    public LogStream CurrentStream { get; private set; }

    /// <summary>Gets a value indicating whether the current payload follows the previous one in the same frame.</summary>
    public bool IsContinuation { get; private set; }

    /// <summary>Gets the payload of the current frame, or a part of it when it is long.</summary>
    public ReadOnlySpan<byte> CurrentPayload => _payload.AsSpan(0, _payloadLength);

    /// <summary>Gets the payload of the current frame, to write it to a stream asynchronously.</summary>
    public ReadOnlyMemory<byte> CurrentPayloadMemory => _payload.AsMemory(0, _payloadLength);

    /// <summary>Reads the next frame that has a payload, or the next part of the payload of the current frame.</summary>
    /// <returns><see langword="false"/> when the stream ended between two frames.</returns>
    /// <exception cref="EndOfStreamException">The stream ended in the middle of a frame.</exception>
    /// <exception cref="ContainerRuntimeException">The stream is not multiplexed, or the daemon reported an error in it.</exception>
    public async ValueTask<bool> ReadFrameAsync(CancellationToken cancellationToken)
    {
        IsContinuation = _remainingPayloadLength > 0;
        if (IsContinuation)
        {
            await ReadPayloadPartAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        while (true)
        {
            if (!await FillHeaderAsync(cancellationToken).ConfigureAwait(false))
                return false;

            var payloadLength = BinaryPrimitives.ReadInt32BigEndian(_header.AsSpan(4));
            if (_header[0] > 3 || _header[1] != 0 || _header[2] != 0 || _header[3] != 0 || payloadLength < 0)
                throw new ContainerRuntimeException("The response of the Docker API is not valid: the header of a frame was expected.");

            if (payloadLength is 0)
                continue;

            // This stream does not come from the container: the daemon uses it to report why it cannot go on
            if (_header[0] is 3)
            {
                await ReadPayloadAsync(Math.Min(payloadLength, MaxErrorLength), cancellationToken).ConfigureAwait(false);
                throw new ContainerRuntimeException("The Docker daemon reported an error: " + Encoding.UTF8.GetString(CurrentPayload).Trim());
            }

            CurrentStream = _header[0] switch
            {
                2 => LogStream.Stderr,
                _ => LogStream.Stdout,
            };

            _remainingPayloadLength = payloadLength;
            await ReadPayloadPartAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private async ValueTask ReadPayloadPartAsync(CancellationToken cancellationToken)
    {
        var length = Math.Min(_remainingPayloadLength, MaxPayloadPartLength);
        await ReadPayloadAsync(length, cancellationToken).ConfigureAwait(false);
        _remainingPayloadLength -= length;
    }

    private async ValueTask<bool> FillHeaderAsync(CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < HeaderLength)
        {
            var read = await _stream.ReadAsync(_header.AsMemory(offset, HeaderLength - offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return offset != 0 ? throw new EndOfStreamException("Unexpected end of stream while reading Docker API logs.") : false;

            offset += read;
        }

        return true;
    }

    private async ValueTask ReadPayloadAsync(int length, CancellationToken cancellationToken)
    {
        _payloadLength = 0;
        while (_payloadLength < length)
        {
            // The buffer grows with what is received, not with what the header announces
            if (_payloadLength == _payload.Length)
            {
                var payload = ArrayPool<byte>.Shared.Rent((int)Math.Min(length, _payload.Length * 2L));
                CurrentPayload.CopyTo(payload);
                ArrayPool<byte>.Shared.Return(_payload);
                _payload = payload;
            }

            var capacity = Math.Min(length, _payload.Length) - _payloadLength;
            var read = await _stream.ReadAsync(_payload.AsMemory(_payloadLength, capacity), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException("Unexpected end of stream while reading Docker API payload.");

            _payloadLength += read;
        }
    }

    public void Dispose()
    {
        var payload = _payload;
        _payload = [];
        _payloadLength = 0;
        if (payload.Length > 0)
            ArrayPool<byte>.Shared.Return(payload);
    }
}
