namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The bytes of the codestream that were received and not parsed yet, in a buffer rented from the operation scope
/// (<see cref="AllocationKind.DecoderState"/>). The buffer grows with the bytes actually received, never with a size the
/// codestream announces.
/// </summary>
/// <remarks>
/// The bytes that are discarded stay in the buffer until the bytes that follow them need their place: a codestream received
/// at once, whose headers and payloads are discarded one after the other, is not moved each time.
/// </remarks>
internal sealed class JpegXlCodestreamBuffer : IDisposable
{
    private const int InitialCapacity = 4096;

    private readonly AllocationScope _scope;
    private PooledBuffer? _buffer;

    public JpegXlCodestreamBuffer(AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
    }

    /// <summary>Gets the number of bytes held.</summary>
    public int Length { get; private set; }

    /// <summary>Gets the position of the first byte held in <see cref="Data"/>: 0 until <see cref="Discard"/> is called.</summary>
    public int Offset { get; private set; }

    /// <summary>Gets the number of bytes that were moved in memory to make room for others: at most about as many as were received.</summary>
    internal long MovedBytes { get; private set; }

    /// <summary>Gets the underlying array: the bytes are the <see cref="Length"/> bytes that start at <see cref="Offset"/>.</summary>
    public byte[] Data => _buffer?.RawBuffer ?? [];

    public ReadOnlySpan<byte> Span => Data.AsSpan(Offset, Length);

    /// <summary>Appends received bytes.</summary>
    public void Append(ReadOnlySpan<byte> data)
    {
        var required = (long)Length + data.Length;
        if (required > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(_scope.Limits);

        if (_buffer is null || _buffer.Capacity - Offset < required)
        {
            if (_buffer is not null && Length <= Offset && _buffer.Capacity >= required)
            {
                // The bytes are moved over discarded bytes that are at least as many: each byte received pays for one move
                Span.CopyTo(_buffer.RawBuffer);
            }
            else
            {
                var capacity = (int)Math.Min(CheckedSizes.MaxBufferLength, Math.Max(required, Math.Max(InitialCapacity, (long)(_buffer?.Capacity ?? 0) * 2)));
                var larger = _scope.Rent(capacity, AllocationKind.DecoderState, clear: false);
                Span.CopyTo(larger.RawBuffer);
                _buffer?.Dispose();
                _buffer = larger;
            }

            MovedBytes += Length;
            Offset = 0;
        }

        data.CopyTo(_buffer.RawBuffer.AsSpan(Offset + Length));
        Length = (int)required;
    }

    /// <summary>Removes the first <paramref name="count"/> bytes.</summary>
    public void Discard(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Length);
        Offset += count;
        Length -= count;
        if (Length == 0)
        {
            // Nothing is kept between two frames: give the memory back
            Dispose();
        }
    }

    public void Dispose()
    {
        _buffer?.Dispose();
        _buffer = null;
        Offset = 0;
        Length = 0;
    }
}
