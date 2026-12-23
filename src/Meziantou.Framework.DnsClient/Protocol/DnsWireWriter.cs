using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.DnsClient.Protocol;

/// <summary>
/// Writes the DNS wire format to a buffer rented from the pool. The writer must be disposed, and must not be copied:
/// each copy would return the same buffer.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal ref struct DnsWireWriter : IDisposable
{
    private byte[] _buffer;
    private int _position;

    public DnsWireWriter()
        : this(512)
    {
    }

    public DnsWireWriter(int initialCapacity)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
        _position = 0;
    }

    /// <summary>Returns the buffer to the pool. <see cref="WrittenSpan"/> must not be used afterwards.</summary>
    public void Dispose()
    {
        var buffer = _buffer;
        _buffer = [];
        _position = 0;
        if (buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public readonly int Position => _position;

    /// <summary>The bytes written so far, valid until the next write or <see cref="Dispose"/>.</summary>
    public readonly ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _position);

    public byte[] ToArray()
    {
        var result = new byte[_position];
        _buffer.AsSpan(0, _position).CopyTo(result);
        return result;
    }

    public void WriteUInt16(ushort value)
    {
        EnsureCapacity(2);
        BinaryPrimitives.WriteUInt16BigEndian(_buffer.AsSpan(_position), value);
        _position += 2;
    }

    public void WriteUInt32(uint value)
    {
        EnsureCapacity(4);
        BinaryPrimitives.WriteUInt32BigEndian(_buffer.AsSpan(_position), value);
        _position += 4;
    }

    /// <summary>Writes the low 48 bits of <paramref name="value"/>.</summary>
    public void WriteUInt48(ulong value)
    {
        WriteUInt16((ushort)(value >> 32));
        WriteUInt32((uint)value);
    }

    public void WriteByte(byte value)
    {
        EnsureCapacity(1);
        _buffer[_position++] = value;
    }

    public void WriteBytes(scoped ReadOnlySpan<byte> data)
    {
        EnsureCapacity(data.Length);
        data.CopyTo(_buffer.AsSpan(_position));
        _position += data.Length;
    }

    public void WriteZeros(int count)
    {
        EnsureCapacity(count);
        _buffer.AsSpan(_position, count).Clear();
        _position += count;
    }

    public void WriteDomainName(string name)
    {
        if (string.IsNullOrEmpty(name) || name is ".")
        {
            WriteByte(0);
            return;
        }

        var span = name.AsSpan();
        if (DnsName.EndsWithUnescapedDot(span))
        {
            span = span[..^1];
        }

        var totalLength = 1; // the terminating root label
        Span<byte> labelBuffer = stackalloc byte[DnsName.MaxLabelLength];

        foreach (var label in DnsName.EnumerateLabels(span))
        {
            var byteCount = DnsName.DecodeLabel(label, labelBuffer);
            if (byteCount is 0)
                throw new DnsProtocolException("Invalid domain name: labels must be between 1 and 63 bytes.");

            totalLength += byteCount + 1;
            if (totalLength > DnsName.MaxLength)
                throw new DnsProtocolException($"Domain name exceeds the maximum length of {DnsName.MaxLength} bytes.");

            WriteByte((byte)byteCount);
            WriteBytes(labelBuffer[..byteCount]);
        }

        WriteByte(0); // Root label
    }

    public void WriteUInt16At(ushort value, int position)
    {
        BinaryPrimitives.WriteUInt16BigEndian(_buffer.AsSpan(position), value);
    }

    private void EnsureCapacity(int additionalBytes)
    {
        var required = _position + additionalBytes;
        if (required <= _buffer.Length)
            return;

        var newSize = Math.Max(_buffer.Length * 2, required);
        var oldBuffer = _buffer;
        var newBuffer = ArrayPool<byte>.Shared.Rent(newSize);
        oldBuffer.AsSpan(0, _position).CopyTo(newBuffer);
        _buffer = newBuffer;
        ArrayPool<byte>.Shared.Return(oldBuffer);
    }
}
