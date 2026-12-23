using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using Meziantou.Framework.DnsServer.Protocol.Records;

namespace Meziantou.Framework.DnsServer.Protocol.Wire;

[StructLayout(LayoutKind.Auto)]
internal ref struct DnsWireWriter : IDisposable
{
    /// <summary>The maximum length of a single label (RFC 1035 2.3.4).</summary>
    private const int MaxLabelLength = 63;

    /// <summary>The highest offset a compression pointer can address, as it only carries 14 bits.</summary>
    private const int MaxPointerOffset = 0x3FFF;

    /// <summary>The number of entries of the name table when it is first rented: a power of two.</summary>
    private const int InitialNameTableSize = 32;

    /// <summary>The bits of a name table entry that hold the offset of the name plus one; 0 marks an empty entry.</summary>
    private const int NameOffsetMask = 0xFFFF;

    /// <summary>
    /// Marks a name table entry whose text ends with a dot. A name ending with two dots keeps one after the trailing
    /// dot is removed, and its suffixes are distinct keys from the same suffixes without the dot, although both are
    /// written with the same labels: "b." only matches "b.", and "b" only matches "b".
    /// </summary>
    private const int NameTrailingDotFlag = 0x10000;

    private byte[] _buffer;
    private int _position;

    // The suffixes written so far, for name compression: an open-addressing table rented from the pool, whose entries
    // are pairs of (randomized case-insensitive hash of the text, (offset + 1) | NameTrailingDotFlag). A hit is confirmed by
    // comparing the text with the labels written at the offset, so the table holds no string.
    private int[]? _nameTable;
    private int _nameTableMask;
    private int _nameCount;

    public DnsWireWriter()
        : this(512)
    {
    }

    public DnsWireWriter(int initialCapacity)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
        _position = 0;
    }

    /// <summary>Returns the scratch buffer to the pool. <see cref="ToArray"/> must be called before.</summary>
    public void Dispose()
    {
        var buffer = _buffer;
        _buffer = [];
        if (buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        var nameTable = _nameTable;
        _nameTable = null;
        if (nameTable is not null)
        {
            ArrayPool<int>.Shared.Return(nameTable);
        }
    }

    public readonly int Position => _position;

    /// <summary>The bytes written so far.</summary>
    public readonly ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _position);

    /// <summary>Removes everything written so far, and keeps the buffers.</summary>
    public void Clear()
    {
        _position = 0;
        _nameCount = 0;
        _nameTable?.AsSpan(0, (_nameTableMask + 1) * 2).Clear();
    }

    /// <summary>
    /// Removes the bytes written since <paramref name="position"/>. The names they held can still be found for compression, so
    /// only data without a compressible name can be written after this call.
    /// </summary>
    public void Truncate(int position)
    {
        Debug.Assert(position <= _position);
        _position = position;
    }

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

    public void WriteInt32(int value)
    {
        EnsureCapacity(4);
        BinaryPrimitives.WriteInt32BigEndian(_buffer.AsSpan(_position), value);
        _position += 4;
    }

    public void WriteUInt32(uint value)
    {
        EnsureCapacity(4);
        BinaryPrimitives.WriteUInt32BigEndian(_buffer.AsSpan(_position), value);
        _position += 4;
    }

    public void WriteByte(byte value)
    {
        EnsureCapacity(1);
        _buffer[_position++] = value;
    }

    public void WriteBytes(ReadOnlySpan<byte> data)
    {
        EnsureCapacity(data.Length);
        data.CopyTo(_buffer.AsSpan(_position));
        _position += data.Length;
    }

    /// <summary>Writes the bytes of an address in network order: 4 bytes for IPv4, 16 bytes for IPv6.</summary>
    public void WriteIPAddress(IPAddress address)
    {
        EnsureCapacity(16);
        var written = address.TryWriteBytes(_buffer.AsSpan(_position), out var bytesWritten);
        Debug.Assert(written);
        _position += bytesWritten;
    }

    /// <summary>Writes a domain name in full, without using compression pointers.</summary>
    public void WriteDomainName(string name) => WriteDomainNameCore(name, compress: false);

    /// <summary>
    /// Writes a domain name, reusing an earlier occurrence through a compression pointer when possible.
    /// Only valid for owner names and for the record types defined in RFC 1035; RFC 3597 3 forbids
    /// compression inside the data of any type defined later.
    /// </summary>
    public void WriteCompressibleDomainName(string name) => WriteDomainNameCore(name, compress: true);

    private void WriteDomainNameCore(string name, bool compress)
    {
        var span = name.AsSpan();
        if (span.Length > 0 && span[^1] == '.')
        {
            span = span[..^1];
        }

        if (span.IsEmpty)
        {
            WriteByte(0);
            return;
        }

        var encodedLength = 1; // the terminating root label
        var remaining = span;

        while (!remaining.IsEmpty)
        {
            if (compress)
            {
                var hash = GetNameHash(remaining);
                var matchOffset = FindName(remaining, hash);
                if (matchOffset >= 0)
                {
                    EnsureDomainNameLength(name, encodedLength + 2);
                    WriteUInt16((ushort)(0xC000 | matchOffset));
                    return;
                }

                if (_position <= MaxPointerOffset)
                {
                    AddName(hash, (_position + 1) | (remaining[^1] is '.' ? NameTrailingDotFlag : 0));
                }
            }

            var separatorIndex = remaining.IndexOf('.');
            ReadOnlySpan<char> label;
            if (separatorIndex < 0)
            {
                label = remaining;
                remaining = [];
            }
            else
            {
                label = remaining[..separatorIndex];
                remaining = remaining[(separatorIndex + 1)..];
            }

            if (label.IsEmpty || label.Length > MaxLabelLength)
                throw new DnsProtocolException($"Invalid domain name label length: {label.Length}. Labels must be between 1 and {MaxLabelLength} bytes.");

            if (!Ascii.IsValid(label))
                throw new DnsProtocolException($"Domain name '{name}' contains non-ASCII characters. Convert internationalized names to their punycode (IDNA) form before encoding them.");

            encodedLength += label.Length + 1;
            EnsureDomainNameLength(name, encodedLength);

            WriteByte((byte)label.Length);
            EnsureCapacity(label.Length);
            Ascii.FromUtf16(label, _buffer.AsSpan(_position), out var bytesWritten);
            _position += bytesWritten;
        }

        WriteByte(0); // Root label
    }

    /// <summary>
    /// Computes a hash of <paramref name="text"/> that ignores case. The names come from the clients (the questions are
    /// copied into the response), so the hash is randomized per process: a client cannot choose names whose hashes
    /// collide to make the lookups walk long chains of entries.
    /// </summary>
    private static int GetNameHash(ReadOnlySpan<char> text) => string.GetHashCode(text, StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns the offset of an earlier occurrence of <paramref name="text"/>, ignoring the case of ASCII letters, or -1.</summary>
    private readonly int FindName(ReadOnlySpan<char> text, int hash)
    {
        var table = _nameTable;
        if (table is null)
            return -1;

        var index = hash & _nameTableMask;
        while (true)
        {
            var entry = table[(index * 2) + 1];
            if (entry is 0)
                return -1;

            if (table[index * 2] == hash)
            {
                var offset = (entry & NameOffsetMask) - 1;
                if (NameEquals(offset, (entry & NameTrailingDotFlag) is not 0, text))
                    return offset;
            }

            index = (index + 1) & _nameTableMask;
        }
    }

    /// <summary>
    /// Returns whether <paramref name="text"/> is, ignoring the case of ASCII letters, the suffix written at
    /// <paramref name="offset"/>, whose text ended with a dot when <paramref name="endsWithDot"/> is true: the comparison
    /// of a name table entry whose hash matches.
    /// </summary>
    internal readonly bool NameEquals(int offset, bool endsWithDot, ReadOnlySpan<char> text)
    {
        var textEndsWithDot = !text.IsEmpty && text[^1] is '.';
        return textEndsWithDot == endsWithDot && NameMatches(offset, textEndsWithDot ? text[..^1] : text);
    }

    /// <summary>
    /// Returns whether the labels written at <paramref name="offset"/>, following compression pointers, are the labels of
    /// <paramref name="text"/>, ignoring the case of ASCII letters, and end with the root label exactly where the text ends.
    /// The written labels are ASCII, and <see cref="StringComparer.OrdinalIgnoreCase"/> never equates a non-ASCII character
    /// with an ASCII one, so comparing ASCII only gives the same result.
    /// </summary>
    private readonly bool NameMatches(int offset, ReadOnlySpan<char> text)
    {
        // Only read what was written: the labels of the name being written are not followed by the root label yet
        var written = WrittenSpan;
        while (true)
        {
            if ((uint)offset >= (uint)written.Length)
                return false;

            int length = written[offset];
            if ((length & 0xC0) is 0xC0)
            {
                if (offset + 1 >= written.Length)
                    return false;

                var target = ((length & 0x3F) << 8) | written[offset + 1];
                Debug.Assert(target < offset, "The writer only writes pointers to earlier names");
                offset = target;
                continue;
            }

            // The stored name ends while the text has another label
            if (length is 0)
                return false;

            var separatorIndex = text.IndexOf('.');
            var label = separatorIndex < 0 ? text : text[..separatorIndex];
            if (label.Length != length || offset + 1 + length > written.Length || !Ascii.EqualsIgnoreCase(written.Slice(offset + 1, length), label))
                return false;

            offset += 1 + length;
            if (separatorIndex < 0)
                return offset < written.Length && written[offset] is 0;

            text = text[(separatorIndex + 1)..];
        }
    }

    private void AddName(int hash, int entry)
    {
        if (_nameTable is null)
        {
            _nameTable = RentNameTable(InitialNameTableSize);
            _nameTableMask = InitialNameTableSize - 1;
        }
        else if ((_nameCount + 1) * 2 > _nameTableMask + 1)
        {
            GrowNameTable();
        }

        InsertName(_nameTable, _nameTableMask, hash, entry);
        _nameCount++;
    }

    private void GrowNameTable()
    {
        var oldTable = _nameTable!;
        var oldSize = _nameTableMask + 1;
        var newSize = oldSize * 2;
        var newTable = RentNameTable(newSize);
        for (var i = 0; i < oldSize; i++)
        {
            var entry = oldTable[(i * 2) + 1];
            if (entry is not 0)
            {
                InsertName(newTable, newSize - 1, oldTable[i * 2], entry);
            }
        }

        _nameTable = newTable;
        _nameTableMask = newSize - 1;
        ArrayPool<int>.Shared.Return(oldTable);
    }

    private static int[] RentNameTable(int size)
    {
        var table = ArrayPool<int>.Shared.Rent(size * 2);
        table.AsSpan(0, size * 2).Clear();
        return table;
    }

    private static void InsertName(int[] table, int mask, int hash, int entry)
    {
        var index = hash & mask;
        while (table[(index * 2) + 1] is not 0)
        {
            index = (index + 1) & mask;
        }

        table[index * 2] = hash;
        table[(index * 2) + 1] = entry;
    }

    private static void EnsureDomainNameLength(string name, int encodedLength)
    {
        if (encodedLength > DnsWireReader.MaxDomainNameLength)
            throw new DnsProtocolException($"Domain name '{name}' exceeds the maximum encoded length of {DnsWireReader.MaxDomainNameLength} bytes.");
    }

    /// <summary>Writes a string prefixed with its length, at most 255 bytes (RFC 1035 3.3).</summary>
    public void WriteCharacterString(DnsCharacterString value)
    {
        if (value.TextValue is { } text)
        {
            WriteCharacterString(text);
        }
        else
        {
            WriteCharacterString(value.Bytes.Span);
        }
    }

    public void WriteCharacterString(string value)
    {
        WriteCharacterStringLength(Encoding.UTF8.GetByteCount(value));
        WriteString(value);
    }

    public void WriteCharacterString(ReadOnlySpan<byte> value)
    {
        WriteCharacterStringLength(value.Length);
        WriteBytes(value);
    }

    /// <summary>Writes a string without a length prefix, for record data that runs to the end of the record.</summary>
    public void WriteString(DnsCharacterString value)
    {
        if (value.TextValue is { } text)
        {
            WriteString(text);
        }
        else
        {
            WriteBytes(value.Bytes.Span);
        }
    }

    private void WriteString(string value)
    {
        EnsureCapacity(Encoding.UTF8.GetByteCount(value));
        _position += Encoding.UTF8.GetBytes(value, _buffer.AsSpan(_position));
    }

    private void WriteCharacterStringLength(int length)
    {
        if (length > 255)
            throw new DnsProtocolException($"Character string too long: {length} bytes. Maximum is 255.");

        WriteByte((byte)length);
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
        var newBuffer = ArrayPool<byte>.Shared.Rent(newSize);
        _buffer.AsSpan(0, _position).CopyTo(newBuffer);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = newBuffer;
    }
}
