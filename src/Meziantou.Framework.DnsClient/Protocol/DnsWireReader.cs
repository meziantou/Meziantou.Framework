using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.DnsClient.Protocol;

[StructLayout(LayoutKind.Auto)]
internal ref struct DnsWireReader
{
    /// <summary>The length of the stack buffer that holds a name in presentation format; longer names use a pooled buffer.</summary>
    private const int StackNameBufferLength = 256;

    /// <summary>The largest offset a compression pointer can refer to.</summary>
    private const int MaxPointerOffset = 0x3FFF;

    private readonly ReadOnlySpan<byte> _message;

    /// <summary>The names already decoded from the message, or a null reference to decode every name.</summary>
    private readonly ref DnsNameCache _cache;

    private int _position;

    public DnsWireReader(ReadOnlySpan<byte> message)
    {
        _message = message;
        _position = 0;
    }

    /// <param name="message">The whole message.</param>
    /// <param name="cache">The cache of the names of <paramref name="message"/>. It must not be shared with another message.</param>
    public DnsWireReader(ReadOnlySpan<byte> message, ref DnsNameCache cache)
        : this(message)
    {
        _cache = ref cache;
    }

    public readonly int Position => _position;

    /// <summary>Gets the number of bytes after <see cref="Position"/>.</summary>
    public readonly int Remaining => _message.Length - _position;

    public ushort ReadUInt16()
    {
        EnsureAvailable(2, "UInt16");
        var value = BinaryPrimitives.ReadUInt16BigEndian(_message[_position..]);
        _position += 2;
        return value;
    }

    public uint ReadUInt32()
    {
        EnsureAvailable(4, "UInt32");
        var value = BinaryPrimitives.ReadUInt32BigEndian(_message[_position..]);
        _position += 4;
        return value;
    }

    public int ReadInt32()
    {
        EnsureAvailable(4, "Int32");
        var value = BinaryPrimitives.ReadInt32BigEndian(_message[_position..]);
        _position += 4;
        return value;
    }

    public byte ReadByte()
    {
        if (_position >= _message.Length)
            throw new DnsProtocolException("Unexpected end of DNS message while reading byte.");

        return _message[_position++];
    }

    public ReadOnlySpan<byte> ReadBytes(int count)
    {
        if (count < 0)
            throw new DnsProtocolException($"Invalid DNS record data length: {count}. The record declares fewer bytes than its fixed fields require.");

        if (count > _message.Length - _position)
            throw new DnsProtocolException($"Unexpected end of DNS message while reading {count} bytes.");

        var span = _message.Slice(_position, count);
        _position += count;
        return span;
    }

    public void Skip(int count)
    {
        if (count < 0)
            throw new DnsProtocolException($"Cannot skip {count} bytes: the count is negative.");

        if (count > _message.Length - _position)
            throw new DnsProtocolException($"Cannot skip {count} bytes: exceeds message boundary.");

        _position += count;
    }

    public readonly ReadOnlySpan<byte> GetBytes(int offset, int count)
    {
        if (offset < 0 || count < 0 || offset > _message.Length || count > _message.Length - offset)
            throw new DnsProtocolException($"Cannot read {count} bytes at offset {offset}: exceeds message boundary.");

        return _message.Slice(offset, count);
    }

    /// <summary>
    /// Creates a reader restricted to <paramref name="length"/> bytes starting at the current position, and advances
    /// this reader past them. Domain names inside the window are still resolved against the whole message, because
    /// compression pointers may target any earlier offset.
    /// </summary>
    public DnsWireReader ReadWindow(int length)
    {
        if (length < 0)
            throw new DnsProtocolException($"Invalid DNS record data length: {length}.");

        if (length > _message.Length - _position)
            throw new DnsProtocolException($"DNS record data length {length} exceeds the message boundary.");

        var window = new DnsWireReader(_message[..(_position + length)], ref _cache) { _position = _position };
        _position += length;
        return window;
    }

    public string ReadDomainName()
    {
        if (Unsafe.IsNullRef(ref _cache))
            return DecodeDomainName(DnsName.MaxLabels, out _, out _);

        var startPosition = _position;
        var startsWithPointer = TryPeekPointer(out var nameOffset);
        if (startsWithPointer)
        {
            if (_cache.TryGetValue(nameOffset, _message.Length, maxPointers: DnsName.MaxLabels, out var cachedName))
            {
                _position += 2;
                return cachedName;
            }
        }
        else
        {
            nameOffset = startPosition;
        }

        var name = DecodeDomainName(DnsName.MaxLabels, out var pointerCount, out var endOffset);

        // The root name does not allocate
        if (name.Length > 0 && nameOffset <= MaxPointerOffset)
        {
            _cache.Add(nameOffset, endOffset, startsWithPointer ? pointerCount - 1 : pointerCount, name);
        }

        return name;
    }

    /// <summary>
    /// Reads a domain name that must not be compressed, such as the algorithm name of a TSIG record (RFC 8945 section 4.2).
    /// RFC 3597 section 4 forbids compressing the names in the data of the types that are not well-known: a server that
    /// does not know the type copies its data as is, so a pointer would refer to another part of the new message.
    /// </summary>
    public string ReadUncompressedDomainName()
    {
        return DecodeDomainName(maxPointers: 0, out _, out _);
    }

    /// <summary>Gets the target of the compression pointer at the current position, if there is a valid one.</summary>
    private readonly bool TryPeekPointer(out int offset)
    {
        if (_message.Length - _position >= 2 && (_message[_position] & 0xC0) is 0xC0)
        {
            offset = BinaryPrimitives.ReadUInt16BigEndian(_message[_position..]) & MaxPointerOffset;
            return offset < _position;
        }

        offset = 0;
        return false;
    }

    /// <param name="maxPointers">The maximum number of compression pointers of the name.</param>
    /// <param name="pointerCount">The number of compression pointers of the name.</param>
    /// <param name="endOffset">The offset after the last byte read to decode the name.</param>
    private string DecodeDomainName(int maxPointers, out int pointerCount, out int endOffset)
    {
        // Most names fit on the stack. An escaped name can reach about 4 characters per byte: when the stack buffer
        // is too small, the name is read again from the same position into a buffer that fits any name.
        var startPosition = _position;
        Span<char> buffer = stackalloc char[StackNameBufferLength];
        var length = ReadDomainNameCore(buffer, _message, ref _position, maxPointers, out pointerCount, out endOffset);
        if (length >= 0)
            return new string(buffer[..length]);

        _position = startPosition;
        var rented = ArrayPool<char>.Shared.Rent(DnsName.MaxPresentationLength);
        try
        {
            length = ReadDomainNameCore(rented, _message, ref _position, maxPointers, out pointerCount, out endOffset);
            Debug.Assert(length >= 0);
            return new string(rented, 0, length);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    private void EnsureAvailable(int count, string what)
    {
        if (count > _message.Length - _position)
            throw new DnsProtocolException($"Unexpected end of DNS message while reading {what}.");
    }

    /// <returns>The number of characters written to <paramref name="buffer"/>, or -1 when the name does not fit in it.</returns>
    private static int ReadDomainNameCore(Span<char> buffer, ReadOnlySpan<byte> message, ref int position, int maxPointers, out int pointerCount, out int endOffset)
    {
        var charsWritten = 0;
        var jumped = false;
        var originalPosition = -1;
        var readEnd = 0;
        var nameLength = 1; // the terminating root label
        pointerCount = 0;
        endOffset = -1;

        while (true)
        {
            // The message is cut at the end of the record data while its names are read
            if (position >= message.Length)
                throw new DnsProtocolException("Unexpected end of DNS message while reading a domain name: the root label is missing.");

            var length = message[position];
            var labelType = length & 0xC0;

            if (length is 0)
            {
                position++;
                endOffset = Math.Max(readEnd, position);
                break;
            }

            // Compression pointer (top 2 bits set)
            if (labelType is 0xC0)
            {
                if (maxPointers is 0)
                    throw new DnsProtocolException("Invalid compression pointer: this domain name must not be compressed.");

                if (++pointerCount > maxPointers)
                    throw new DnsProtocolException("Too many compression pointers in domain name (possible loop).");

                if (position + 1 >= message.Length)
                    throw new DnsProtocolException("Unexpected end of DNS message while reading compression pointer.");

                var pointer = ((length & 0x3F) << 8) | message[position + 1];

                // RFC 1035 4.1.4: a pointer refers to a *prior* occurrence of the name. Requiring a strictly
                // backwards jump keeps the chain finite and makes compression loops impossible to express.
                if (pointer >= position)
                    throw new DnsProtocolException($"Invalid compression pointer to offset {pointer}: pointers must refer to an earlier position in the message.");

                if (!jumped)
                {
                    originalPosition = position + 2;
                }

                // The pointers go backwards, but the labels they refer to can extend past the pointers
                readEnd = Math.Max(readEnd, position + 2);
                position = pointer;
                jumped = true;
                continue;
            }

            if (labelType != 0)
                throw new DnsProtocolException($"Invalid label type: 0x{length:X2}.");

            position++;

            if (length > message.Length - position)
                throw new DnsProtocolException("Domain name label extends beyond message boundary.");

            nameLength += length + 1;
            if (nameLength > DnsName.MaxLength)
                throw new DnsProtocolException($"Domain name exceeds the maximum length of {DnsName.MaxLength} bytes.");

            if (charsWritten > 0)
            {
                if (charsWritten >= buffer.Length)
                    return -1;

                buffer[charsWritten++] = '.';
            }

            if (!DnsName.TryWriteLabel(message.Slice(position, length), buffer[charsWritten..], out var labelCharsWritten))
                return -1;

            charsWritten += labelCharsWritten;
            position += length;
        }

        if (jumped)
        {
            position = originalPosition;
        }

        return charsWritten;
    }
}
