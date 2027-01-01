using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Writes a least-significant-bit-first bit stream (WebP lossless, JPEG XL) into a growable buffer rented from an
/// allocation scope (<see cref="AllocationKind.Temporary"/>): the inverse of <see cref="Vp8LBitReader"/>. A counting writer
/// (<see cref="CreateCounter"/>) only counts the bits: it measures the size of a stream without storing it.
/// </summary>
internal sealed class LsbBitWriter : IDisposable
{
    private const int InitialCapacity = 4096;

    private readonly AllocationScope _scope;
    private readonly bool _countOnly;
    private PooledBuffer? _buffer;
    private bool _disposed;
    private int _length;
    private ulong _bits;
    private int _bitCount;

    public LsbBitWriter(AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
    }

    private LsbBitWriter(AllocationScope scope, bool countOnly)
        : this(scope)
    {
        _countOnly = countOnly;
    }

    /// <summary>Creates a writer that counts the bits written to it without storing them (<see cref="WrittenSpan"/> stays empty).</summary>
    public static LsbBitWriter CreateCounter(AllocationScope scope) => new(scope, countOnly: true);

    /// <summary>Gets the number of complete bytes written so far (pending bits excluded).</summary>
    public int Length => _length;

    /// <summary>Gets the number of bits written so far.</summary>
    public long BitCount => ((long)_length * 8) + _bitCount;

    /// <summary>Writes the low <paramref name="count"/> bits of <paramref name="value"/> (0 to 32 bits).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBits(uint value, int count)
    {
        _bits |= (ulong)(value & (uint)((1UL << count) - 1)) << _bitCount;
        _bitCount += count;
        if (_bitCount >= 32)
        {
            Flush32();
        }
    }

    /// <summary>Pads the last byte with zero bits.</summary>
    public void Finish()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_countOnly)
        {
            _length += (_bitCount + 7) / 8;
            _bits = 0;
            _bitCount = 0;
            return;
        }

        while (_bitCount > 0)
        {
            Ensure(1);
            _buffer!.RawBuffer[_length++] = (byte)_bits;
            _bits >>= 8;
            _bitCount = Math.Max(0, _bitCount - 8);
        }
    }

    /// <summary>Appends whole bytes, when the stream is at a byte boundary (after <see cref="Finish"/>, for example).</summary>
    /// <exception cref="InvalidOperationException">The stream is not at a byte boundary.</exception>
    public void WriteAlignedBytes(ReadOnlySpan<byte> bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_bitCount != 0)
            throw new InvalidOperationException("The bit stream is not at a byte boundary.");

        if (bytes.IsEmpty)
            return;

        if (_countOnly)
        {
            _length += bytes.Length;
            return;
        }

        Ensure(bytes.Length);
        bytes.CopyTo(_buffer!.RawBuffer.AsSpan(_length));
        _length += bytes.Length;
    }

    /// <summary>Appends the bits written so far to another writer, at any bit position. The pending bits stay in both.</summary>
    public void CopyTo(LsbBitWriter destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (_countOnly)
            throw new InvalidOperationException("A counting writer does not store its bits.");

        var bytes = WrittenSpan;
        while (bytes.Length >= sizeof(uint))
        {
            destination.WriteBits(BinaryPrimitives.ReadUInt32LittleEndian(bytes), 32);
            bytes = bytes[sizeof(uint)..];
        }

        foreach (var value in bytes)
        {
            destination.WriteBits(value, 8);
        }

        // Fewer than 32 bits are pending
        destination.WriteBits((uint)_bits, _bitCount);
    }

    /// <summary>Gets the written bytes (call <see cref="Finish"/> first); valid until the writer is disposed or written to.</summary>
    public ReadOnlySpan<byte> WrittenSpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _buffer is null ? default : _buffer.RawBuffer.AsSpan(0, _length);
        }
    }

    /// <summary>Gets the written bytes (call <see cref="Finish"/> first).</summary>
    /// <remarks>
    /// The memory is a view of a pooled buffer: it is valid until the writer is disposed or written to (a write can move the
    /// bytes to a larger buffer and return the previous one). Copy the bytes to keep them longer.
    /// </remarks>
    public ReadOnlyMemory<byte> WrittenMemory
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _buffer is null ? default : _buffer.RawBuffer.AsMemory(0, _length);
        }
    }

    public void Dispose()
    {
        _disposed = true;

        // WriteBits checks nothing but the number of pending bits: with 32 of them, its next call flushes, and Flush32
        // throws. The writes of every size and of the counting writers are rejected without a check in the inlined path
        _bitCount = 32;
        _buffer?.Dispose();
        _buffer = null;
    }

    private void Flush32()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_countOnly)
        {
            _length += 4;
            _bits >>= 32;
            _bitCount -= 32;
            return;
        }

        Ensure(4);
        var data = _buffer!.RawBuffer;
        data[_length] = (byte)_bits;
        data[_length + 1] = (byte)(_bits >> 8);
        data[_length + 2] = (byte)(_bits >> 16);
        data[_length + 3] = (byte)(_bits >> 24);
        _length += 4;
        _bits >>= 32;
        _bitCount -= 32;
    }

    private void Ensure(int count)
    {
        if (_buffer is not null && _buffer.Capacity - _length >= count)
            return;

        // A write after Dispose would rent a buffer that nothing returns
        ObjectDisposedException.ThrowIf(_disposed, this);

        var required = (long)_length + count;
        var capacity = Math.Max(required, Math.Max(InitialCapacity, (long)(_buffer?.Capacity ?? 0) * 2));
        if (required > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(_scope.Limits);

        capacity = Math.Min(capacity, CheckedSizes.MaxBufferLength);
        var larger = _scope.Rent((int)capacity, AllocationKind.Temporary, clear: false);
        if (_buffer is not null)
        {
            _buffer.RawBuffer.AsSpan(0, _length).CopyTo(larger.RawBuffer);
            _buffer.Dispose();
        }

        _buffer = larger;
    }
}
