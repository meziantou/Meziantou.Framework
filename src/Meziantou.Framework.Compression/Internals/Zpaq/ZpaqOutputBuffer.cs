using System.Buffers.Binary;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>A buffer of bytes that grows.</summary>
internal sealed class ZpaqOutputBuffer(int capacity = 256)
{
    private byte[] _data = new byte[capacity];

    public int Length { get; private set; }

    public Span<byte> Written => _data.AsSpan(0, Length);

    public void Write(byte value)
    {
        if (Length == _data.Length)
        {
            Grow(1);
        }

        _data[Length++] = value;
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        data.CopyTo(GetSpan(data.Length));
        Length += data.Length;
    }

    public void WriteUInt32LittleEndian(uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(GetSpan(sizeof(uint)), value);
        Length += sizeof(uint);
    }

    public void WriteUInt32BigEndian(uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(GetSpan(sizeof(uint)), value);
        Length += sizeof(uint);
    }

    public void WriteInt64LittleEndian(long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(GetSpan(sizeof(long)), value);
        Length += sizeof(long);
    }

    public byte[] ToArray() => Written.ToArray();

    /// <summary>Gets the array, whose first <see cref="Length"/> bytes are written.</summary>
    public byte[] GetBuffer() => _data;

    public void Clear() => Length = 0;

    private Span<byte> GetSpan(int length)
    {
        if (length > _data.Length - Length)
        {
            Grow(length);
        }

        return _data.AsSpan(Length, length);
    }

    private void Grow(int length)
    {
        Array.Resize(ref _data, (int)Math.Min(Array.MaxLength, Math.Max(_data.Length * 2L, (long)Length + length)));
    }
}
