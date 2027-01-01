using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>Writes bits from the lowest one of each byte, as Deflate does, to a buffer that grows.</summary>
internal sealed class DeflateBitWriter : IDisposable
{
    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
    private int _length;
    private ulong _bits;
    private int _bitCount;

    /// <summary>Gets the number of bits written after the last complete byte.</summary>
    public int BitOffset => _bitCount & 7;

    /// <summary>Makes room for <paramref name="byteCount"/> bytes: <see cref="Write"/> does not check the space that is left.</summary>
    public void EnsureCapacity(int byteCount)
    {
        var required = _length + byteCount + (2 * sizeof(ulong));
        if (required <= _buffer.Length)
            return;

        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(required, _buffer.Length * 2));
        _buffer.AsSpan(0, _length).CopyTo(buffer);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = buffer;
    }

    /// <summary>Writes at most 56 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ulong value, int bitCount)
    {
        _bits |= value << _bitCount;
        _bitCount += bitCount;
        BinaryPrimitives.WriteUInt64LittleEndian(_buffer.AsSpan(_length), _bits);
        var byteCount = _bitCount >> 3;
        _length += byteCount;
        _bits >>= byteCount << 3;
        _bitCount &= 7;
    }

    /// <summary>Writes zeros up to the end of the current byte.</summary>
    public void AlignToByte()
    {
        if (_bitCount != 0)
        {
            Write(0, 8 - _bitCount);
        }
    }

    /// <summary>Writes bytes, after <see cref="AlignToByte"/>.</summary>
    public void WriteBytes(ReadOnlySpan<byte> data)
    {
        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;
    }

    /// <summary>Writes the complete bytes to a stream.</summary>
    public void WriteTo(Stream output)
    {
        output.Write(_buffer, 0, _length);
        _length = 0;
    }

    public void Dispose()
    {
        if (_buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = [];
        }
    }
}
