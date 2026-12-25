using System.Text;

namespace Meziantou.Framework.WasmEngine.Text;

/// <summary>Writes the binary format.</summary>
internal sealed class ByteWriter
{
    private byte[] _bytes = [];

    public int Length { get; private set; }

    public ReadOnlySpan<byte> WrittenSpan => _bytes.AsSpan(0, Length);

    public void Byte(byte value)
    {
        if (Length == _bytes.Length)
        {
            Grow(1);
        }

        _bytes[Length++] = value;
    }

    public void Bytes(ReadOnlySpan<byte> value)
    {
        if (value.Length > _bytes.Length - Length)
        {
            Grow(value.Length);
        }

        value.CopyTo(_bytes.AsSpan(Length));
        Length += value.Length;
    }

    private void Grow(int count)
    {
        // The maximum length of an array of bytes is 0x7FFFFFC7
        var length = Math.Max(Math.Max(32, checked(Length + count)), (int)Math.Min(_bytes.Length * 2L, 0x7FFFFFC7));
        Array.Resize(ref _bytes, length);
    }

    public void Append(ByteWriter other) => Bytes(other.WrittenSpan);

    /// <summary>Removes the bytes from <paramref name="length"/>.</summary>
    public void Truncate(int length) => Length = length;

    public void U32(ulong value)
    {
        while (value >= 0x80)
        {
            Byte((byte)(value | 0x80));
            value >>= 7;
        }

        Byte((byte)value);
    }

    public void S64(long value)
    {
        while (value is < -0x40 or >= 0x40)
        {
            Byte((byte)(value | 0x80));
            value >>= 7;
        }

        Byte((byte)(value & 0x7F));
    }

    public void Name(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        U32((uint)bytes.Length);
        Bytes(bytes);
    }

    public void Vector(ByteWriter content, int count)
    {
        U32((uint)count);
        Append(content);
    }

    public void Section(byte id, ByteWriter content)
    {
        Byte(id);
        U32((uint)content.Length);
        Append(content);
    }

    public void Section(byte id, ByteWriter content, int count)
    {
        Byte(id);
        U32((uint)(content.Length + GetU32Length((uint)count)));
        Vector(content, count);
    }

    private static int GetU32Length(uint value)
    {
        var length = 1;
        for (; value >= 0x80; value >>= 7)
        {
            length++;
        }

        return length;
    }

    public byte[] ToArray() => WrittenSpan.ToArray();
}
