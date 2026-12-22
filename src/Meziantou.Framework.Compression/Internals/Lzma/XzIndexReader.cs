using System.Buffers.Binary;
using System.IO.Hashing;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Reads the index of an XZ stream and the stream footer that follows it. Each method returns <see langword="false"/> when the
/// input must be filled before it is called again.
/// </summary>
internal sealed class XzIndexReader(LzmaInputBuffer input)
{
    // A record has two numbers of at most 9 bytes. Its last byte is followed by the CRC32 of the index and by the stream
    // footer, so asking for the largest size does not wait for bytes that are after the stream.
    private const int MaxNumberSize = 9;

    private readonly Crc32 _crc = new();
    private readonly long _start = input.TotalConsumed;

    /// <summary>Gets the number of records that are not read yet.</summary>
    public ulong RemainingRecords { get; private set; }

    /// <summary>Reads the first byte of the index, 0, and the number of records.</summary>
    public bool TryReadCount()
    {
        if (!input.IsBuffered(1 + MaxNumberSize))
            return false;

        if (input.Available == 0 || input.AvailableSpan[0] != 0)
            throw new InvalidDataException("The XZ data is corrupt: the index is missing.");

        var position = 1;
        RemainingRecords = XzFormat.ReadVarInt(input.AvailableSpan, ref position);
        Consume(position);
        return true;
    }

    /// <summary>Reads the next record.</summary>
    public bool TryReadRecord(out ulong unpaddedSize, out ulong uncompressedSize)
    {
        unpaddedSize = 0;
        uncompressedSize = 0;
        if (!input.IsBuffered(2 * MaxNumberSize))
            return false;

        var position = 0;
        unpaddedSize = XzFormat.ReadVarInt(input.AvailableSpan, ref position);
        uncompressedSize = XzFormat.ReadVarInt(input.AvailableSpan, ref position);
        Consume(position);
        RemainingRecords--;
        return true;
    }

    /// <summary>Verifies the end of the index and the stream footer.</summary>
    public bool TryReadEnd(int checkType)
    {
        var padding = (int)(-(input.TotalConsumed - _start) & 3);
        if (!input.IsBuffered(padding + 4 + XzFormat.StreamFooterSize))
            return false;

        if (input.AvailableSpan[..Math.Min(padding, input.Available)].ContainsAnyExcept((byte)0))
            throw new InvalidDataException("The XZ data is corrupt: the padding of the index is not zero.");

        if (input.Available >= padding)
        {
            Consume(padding);
        }

        if (_crc.GetCurrentHashAsUInt32() != BinaryPrimitives.ReadUInt32LittleEndian(input.ReadExactly(4)))
            throw new InvalidDataException("The XZ data is corrupt: the CRC32 of the index does not match.");

        var indexSize = input.TotalConsumed - _start;
        var backwardSize = XzFormat.ParseStreamFooter(input.ReadExactly(XzFormat.StreamFooterSize), out var footerCheckType);
        if (footerCheckType != checkType)
            throw new InvalidDataException("The XZ data is corrupt: the flags of the stream footer do not match the stream header.");

        if (backwardSize != indexSize)
            throw new InvalidDataException("The XZ data is corrupt: the size of the index does not match the stream footer.");

        return true;
    }

    private void Consume(int count)
    {
        _crc.Append(input.AvailableSpan[..count]);
        input.Position += count;
    }
}
