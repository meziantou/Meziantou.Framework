using System.Buffers.Binary;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>Writes the bits of a JPEG XR codestream, the most significant one first.</summary>
internal sealed class JpegXrBitstreamWriter(AllocationScope scope) : IDisposable
{
    private readonly PooledPayloadWriter _payload = new(scope);
    private ulong _bits;
    private int _bitCount;

    /// <summary>Gets the bytes written, up to the last call to <see cref="Align"/>.</summary>
    public ReadOnlySpan<byte> WrittenSpan => _payload.WrittenSpan;

    /// <summary>Gets the bytes written, up to the last call to <see cref="Align"/>.</summary>
    public ReadOnlyMemory<byte> WrittenMemory => _payload.WrittenMemory;

    public void Write(bool value) => Write(value ? 1u : 0u, 1);

    /// <summary>Writes the low-order bits of a value.</summary>
    /// <param name="value">The value, whose other bits are zero.</param>
    /// <param name="count">The number of bits, from 0 to 32.</param>
    public void Write(uint value, int count)
    {
        // Less than 32 bits wait, so 32 more fit
        _bits = (_bits << count) | value;
        _bitCount += count;
        if (_bitCount >= 32)
        {
            _bitCount -= 32;
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)(_bits >> _bitCount));
            _payload.Write(bytes);
        }
    }

    /// <summary>Writes the symbol of a code and updates its discriminants.</summary>
    public void Write(JpegXrAdaptiveVlc code, int symbol)
    {
        WriteWithoutCount(code, symbol);
        code.Count(symbol);
    }

    /// <summary>Writes the symbol of a code whose table never changes.</summary>
    public void WriteWithoutCount(JpegXrAdaptiveVlc code, int symbol)
    {
        var (bits, length) = code.GetCode(symbol);
        Write((uint)bits, length);
    }

    /// <summary>Writes zeros up to the next byte, and makes every byte available.</summary>
    public void Align()
    {
        Write(0, -_bitCount & 7);
        while (_bitCount > 0)
        {
            _bitCount -= 8;
            _payload.Write((byte)(_bits >> _bitCount));
        }
    }

    /// <summary>Forgets the bytes written, and keeps the buffer.</summary>
    public void Reset()
    {
        _payload.Reset();
        _bits = 0;
        _bitCount = 0;
    }

    public void Dispose() => _payload.Dispose();
}
