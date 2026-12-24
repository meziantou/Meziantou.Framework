using System.Buffers;
using System.Buffers.Binary;

namespace Meziantou.Framework.Tds.Protocol;

internal static class TdsPacketReader
{
    /// <summary>Reads a message. Returns <see langword="null"/> at the end of the stream.</summary>
    /// <param name="stream">The stream to read the message from.</param>
    /// <param name="maxMessageSize">The maximum size of the message, without the headers of its packets.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    /// <param name="nextPacketsStream">The stream to read the packets that follow the first one from, when it is not <paramref name="stream"/>.</param>
    /// <param name="progress">Tells whether a part of the message was received.</param>
    public static async ValueTask<TdsPacket?> ReadAsync(Stream stream, int maxMessageSize, CancellationToken cancellationToken, Stream? nextPacketsStream = null, ReadProgress? progress = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMessageSize);

        TdsPacketType? messageType = null;
        byte[]? payload = null;
        var payloadLength = 0;
        var header = ArrayPool<byte>.Shared.Rent(8);

        try
        {
            while (true)
            {
                if (!await TryReadExactlyAsync(stream, header.AsMemory(0, 8), progress, cancellationToken).ConfigureAwait(false))
                {
                    if (payloadLength == 0)
                    {
                        return null;
                    }

                    throw new InvalidDataException("Unexpected end of stream while reading TDS packet header.");
                }

                var packetType = (TdsPacketType)header[0];
                var status = (TdsPacketStatus)header[1];
                var packetLength = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2));
                if (packetLength < 8)
                {
                    throw new InvalidDataException("Invalid TDS packet length.");
                }

                messageType ??= packetType;
                if (messageType != packetType)
                {
                    throw new InvalidDataException("TDS message packets must share the same packet type.");
                }

                var currentPayloadLength = packetLength - 8;
                if (currentPayloadLength > 0)
                {
                    // A TDS message spans as many packets as the client wants, and the payloads accumulate into a
                    // single buffer. Without a ceiling a client can grow that buffer until the process runs out of
                    // memory, and it can do so before it has authenticated.
                    if (payloadLength + currentPayloadLength > maxMessageSize)
                    {
                        throw new InvalidDataException($"The TDS message exceeds the maximum size of {maxMessageSize} bytes.");
                    }

                    EnsurePayloadCapacity(ref payload, payloadLength + currentPayloadLength, payloadLength);
                    await stream.ReadExactlyAsync(payload.AsMemory(payloadLength, currentPayloadLength), cancellationToken).ConfigureAwait(false);
                    payloadLength += currentPayloadLength;
                }

                stream = nextPacketsStream ?? stream;
                if ((status & TdsPacketStatus.EndOfMessage) == TdsPacketStatus.EndOfMessage)
                {
                    if ((status & TdsPacketStatus.Ignore) == TdsPacketStatus.Ignore)
                    {
                        // The client canceled the message while it was sending it: SqlClient does so when an async
                        // command is canceled or times out in the middle of a request that spans several packets,
                        // and sends an ATTENTION next. The message is incomplete, so processing it could run a part of
                        // a batch or a procedure call with missing parameters: discard it and read the next one.
                        messageType = null;
                        payloadLength = 0;
                        progress?.HasStarted = false;
                        continue;
                    }

                    break;
                }
            }

            return new TdsPacket
            {
                Type = messageType ?? TdsPacketType.TabularResult,
                Payload = payloadLength == 0 ? [] : payload.AsSpan(0, payloadLength).ToArray(),
            };
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
            if (payload is not null)
            {
                ArrayPool<byte>.Shared.Return(payload);
            }
        }
    }

    private static void EnsurePayloadCapacity(ref byte[]? payload, int requiredLength, int existingLength)
    {
        if (payload is null)
        {
            payload = ArrayPool<byte>.Shared.Rent(requiredLength);
            return;
        }

        if (payload.Length >= requiredLength)
            return;

        var newPayloadLength = payload.Length;
        while (newPayloadLength < requiredLength)
        {
            newPayloadLength = checked(newPayloadLength * 2);
        }

        var newPayload = ArrayPool<byte>.Shared.Rent(newPayloadLength);
        payload.AsSpan(0, existingLength).CopyTo(newPayload);
        ArrayPool<byte>.Shared.Return(payload);
        payload = newPayload;
    }

    private static async ValueTask<bool> TryReadExactlyAsync(Stream stream, Memory<byte> destination, ReadProgress? progress, CancellationToken cancellationToken)
    {
        var totalRead = 0;
        while (totalRead < destination.Length)
        {
            var read = await stream.ReadAsync(destination[totalRead..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return totalRead > 0 ? throw new InvalidDataException("Unexpected end of stream.") : false;
            }

            totalRead += read;
            progress?.HasStarted = true;
        }

        return true;
    }

    /// <summary>Tells another thread whether a part of the message being read was received.</summary>
    public sealed class ReadProgress
    {
        private volatile bool _hasStarted;

        public bool HasStarted
        {
            get => _hasStarted;
            set => _hasStarted = value;
        }
    }
}
