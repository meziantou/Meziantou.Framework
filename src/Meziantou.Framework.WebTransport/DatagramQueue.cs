using System.Threading.Channels;

namespace Meziantou.Framework.WebTransport;

/// <summary>The received datagrams that wait for the application. The oldest ones are dropped when there are too many of them, or when they are too large.</summary>
/// <remarks>
/// A QUIC datagram fits in a packet, but a DATAGRAM capsule can be much larger. The size of the queue is bounded by the size
/// that its capacity gives for datagrams of a packet, so the capsules do not make it hold more memory than the QUIC datagrams.
/// </remarks>
internal sealed class DatagramQueue
{
    /// <summary>The size of a QUIC packet on most networks.</summary>
    internal const int PacketSize = 1500;

    private readonly Channel<ReadOnlyMemory<byte>> _datagrams;
    private readonly long _maxSize;
    private readonly Lock _writeLock = new();
    private long _size;

    public DatagramQueue(int capacity)
    {
        capacity = Math.Max(capacity, 1);
        _maxSize = (long)capacity * PacketSize;

        // Two writers: the QUIC datagrams of the connection, and the DATAGRAM capsules of the CONNECT stream
        _datagrams = Channel.CreateBounded<ReadOnlyMemory<byte>>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropOldest }, OnRemoved);
    }

    /// <summary>Gets the number of datagrams in the queue.</summary>
    internal int Count => _datagrams.Reader.Count;

    /// <summary>Gets the number of bytes of the datagrams in the queue.</summary>
    internal long Size => Interlocked.Read(ref _size);

    /// <summary>Adds a datagram, and drops the oldest ones when the queue is full. The last datagram is kept whatever its size.</summary>
    public void Add(ReadOnlyMemory<byte> datagram)
    {
        lock (_writeLock)
        {
            Interlocked.Add(ref _size, datagram.Length);
            if (!_datagrams.Writer.TryWrite(datagram))
            {
                // The queue is completed
                OnRemoved(datagram);
                return;
            }

            while (Size > _maxSize && Count > 1 && _datagrams.Reader.TryRead(out var oldest))
            {
                OnRemoved(oldest);
            }
        }
    }

    /// <summary>Waits for the next datagram.</summary>
    /// <exception cref="ChannelClosedException">The queue is completed and empty.</exception>
    public async ValueTask<ReadOnlyMemory<byte>> ReadAsync(CancellationToken cancellationToken)
    {
        var datagram = await _datagrams.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        OnRemoved(datagram);
        return datagram;
    }

    public void Complete() => _datagrams.Writer.TryComplete();

    private void OnRemoved(ReadOnlyMemory<byte> datagram) => Interlocked.Add(ref _size, -datagram.Length);
}
