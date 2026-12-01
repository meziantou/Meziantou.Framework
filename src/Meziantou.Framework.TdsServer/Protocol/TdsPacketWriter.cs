using System.Buffers;
using System.Buffers.Binary;

namespace Meziantou.Framework.Tds.Protocol;

internal sealed class TdsPacketWriter
{
    private const int HeaderLength = 8;

    private readonly Stream _stream;
    private readonly int _packetSize;
    private byte _packetId = 1;

    public TdsPacketWriter(Stream stream, int packetSize)
    {
        ArgumentNullException.ThrowIfNull(stream);

        _stream = stream;
        _packetSize = Math.Max(packetSize, 512);
    }

    /// <summary>Gets the number of payload bytes each TDS packet can carry.</summary>
    public int PayloadSizePerPacket => _packetSize - HeaderLength;

    /// <summary>Writes a whole message.</summary>
    public ValueTask WriteAsync(TdsPacketType packetType, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        return WriteAsync(packetType, payload, endOfMessage: true, cancellationToken);
    }

    /// <summary>Writes a part of a message. The last part sets <paramref name="endOfMessage"/>.</summary>
    public async ValueTask WriteAsync(TdsPacketType packetType, ReadOnlyMemory<byte> payload, bool endOfMessage, CancellationToken cancellationToken)
    {
        // A message has at least one packet, even when it is empty
        do
        {
            var count = Math.Min(PayloadSizePerPacket, payload.Length);
            var status = endOfMessage && count == payload.Length ? TdsPacketStatus.EndOfMessage : TdsPacketStatus.None;
            await WritePacketAsync(packetType, status, payload[..count], cancellationToken).ConfigureAwait(false);
            payload = payload[count..];
        }
        while (!payload.IsEmpty);
    }

    private async ValueTask WritePacketAsync(TdsPacketType packetType, TdsPacketStatus status, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        // The header and the payload are sent together: Nagle's algorithm delays a payload that follows its header
        var length = HeaderLength + payload.Length;
        var packet = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            packet[0] = (byte)packetType;
            packet[1] = (byte)status;
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2, 2), (ushort)length);
            packet[4] = 0;
            packet[5] = 0;
            packet[6] = _packetId++;
            packet[7] = 0;
            payload.Span.CopyTo(packet.AsSpan(HeaderLength));

            await _stream.WriteAsync(packet.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet);
        }
    }
}
