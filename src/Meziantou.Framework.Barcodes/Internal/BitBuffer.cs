using System.Buffers.Binary;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>Writes bits, most significant bit first.</summary>
internal sealed class BitBuffer
{
    private byte[] _bytes;

    // The bytes that are written, and the bits that follow them: the lowest _pendingBitCount bits, fewer than 32. The bits
    // above them are bits that are already written.
    private int _byteCount;
    private ulong _pendingBits;
    private int _pendingBitCount;

    public BitBuffer()
        : this(new byte[32])
    {
    }

    /// <summary>Creates a buffer that writes in an array, and in a larger one when it is full.</summary>
    public BitBuffer(byte[] bytes)
    {
        _bytes = bytes;
    }

    public int BitCount => (_byteCount * 8) + _pendingBitCount;

    public void Append(int value, int bitCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bitCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bitCount, sizeof(int) * 8);

        _pendingBits = (_pendingBits << bitCount) | ((uint)value & ((1UL << bitCount) - 1));
        _pendingBitCount += bitCount;
        if (_pendingBitCount >= 32)
        {
            _pendingBitCount -= 32;
            WritePendingBits();
        }
    }

    /// <summary>Appends whole bytes.</summary>
    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= sizeof(ulong))
        {
            EnsureCapacity(bytes.Length);
            var destination = _bytes.AsSpan(_byteCount);
            var pendingBits = _pendingBits;
            var pendingBitCount = _pendingBitCount;
            for (; bytes.Length >= sizeof(ulong); bytes = bytes[sizeof(ulong)..])
            {
                // The pending bits, then the first bits of the value: its last ones are the next pending bits
                var value = BinaryPrimitives.ReadUInt64BigEndian(bytes);
                BinaryPrimitives.WriteUInt64BigEndian(destination, (pendingBits << 1 << (63 - pendingBitCount)) | (value >> pendingBitCount));
                destination = destination[sizeof(ulong)..];
                pendingBits = value;
                _byteCount += sizeof(ulong);
            }

            _pendingBits = pendingBits;
        }

        foreach (var value in bytes)
        {
            Append(value, 8);
        }
    }

    private void EnsureCapacity(int byteCount)
    {
        if (_bytes.Length - _byteCount < byteCount)
        {
            Array.Resize(ref _bytes, Math.Max(_byteCount + byteCount, _bytes.Length * 2));
        }
    }

    private void WritePendingBits()
    {
        EnsureCapacity(sizeof(uint));
        BinaryPrimitives.WriteUInt32BigEndian(_bytes.AsSpan(_byteCount), (uint)(_pendingBits >> _pendingBitCount));
        _byteCount += sizeof(uint);
    }

    /// <summary>Copies the bits to the start of a span of at least as many bytes, the last byte being padded with 0.</summary>
    public void CopyTo(Span<byte> destination)
    {
        _bytes.AsSpan(0, _byteCount).CopyTo(destination);
        destination = destination[_byteCount..];
        for (var remaining = _pendingBitCount; remaining > 0; remaining -= 8)
        {
            destination[0] = (byte)(remaining >= 8 ? _pendingBits >> (remaining - 8) : _pendingBits << (8 - remaining));
            destination = destination[1..];
        }
    }

    public byte[] ToByteArray()
    {
        var result = new byte[(BitCount + 7) >> 3];
        CopyTo(result);
        return result;
    }
}
