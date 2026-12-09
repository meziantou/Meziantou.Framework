using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Ogg;

internal sealed class OggPage
{
    public byte Version { get; set; }
    public byte HeaderType { get; set; }
    public long GranulePosition { get; set; }
    public uint SerialNumber { get; set; }
    public uint PageSequenceNumber { get; set; }

    /// <summary>Gets the checksum stored in the page header, as read from the file.</summary>
    public uint Checksum { get; set; }

    public byte[] SegmentTable { get; set; } = [];
    public byte[] Data { get; set; } = [];

    public const byte HeaderTypeContinued = 0x01;
    public const byte HeaderTypeBeginOfStream = 0x02;
    public const byte HeaderTypeEndOfStream = 0x04;

    /// <summary>The number of bytes in a page header before the segment table.</summary>
    public const int FixedHeaderSize = 27;

    /// <summary>The largest page header: the fixed part followed by a segment table of 255 entries.</summary>
    private const int MaxHeaderSize = FixedHeaderSize + 255;

    /// <summary>The offset of the checksum field in the page header.</summary>
    private const int ChecksumOffset = 22;

    public static OggPage? Read(Stream stream, Func<OggPage, bool>? readData = null)
    {
        Span<byte> headerBuf = stackalloc byte[FixedHeaderSize];
        if (stream.ReadAtLeast(headerBuf, FixedHeaderSize, throwOnEndOfStream: false) < FixedHeaderSize)
            return null;

        // Check "OggS" magic
        if (headerBuf[0] != 'O' || headerBuf[1] != 'g' || headerBuf[2] != 'g' || headerBuf[3] != 'S')
            return null;

        var page = new OggPage
        {
            Version = headerBuf[4],
            HeaderType = headerBuf[5],
            GranulePosition = BinaryPrimitives.ReadInt64LittleEndian(headerBuf[6..]),
            SerialNumber = BinaryPrimitives.ReadUInt32LittleEndian(headerBuf[14..]),
            PageSequenceNumber = BinaryPrimitives.ReadUInt32LittleEndian(headerBuf[18..]),
            Checksum = BinaryPrimitives.ReadUInt32LittleEndian(headerBuf[22..]),
        };

        var numSegments = headerBuf[26];
        page.SegmentTable = new byte[numSegments];
        if (stream.ReadAtLeast(page.SegmentTable, numSegments, throwOnEndOfStream: false) < numSegments)
            return null;

        var dataSize = 0;
        foreach (var seg in page.SegmentTable)
            dataSize += seg;

        if (readData is not null && !readData(page))
        {
            if (dataSize > stream.Length - stream.Position)
                return null;

            stream.Seek(dataSize, SeekOrigin.Current);
            return page;
        }

        page.Data = new byte[dataSize];
        if (dataSize > 0 && stream.ReadAtLeast(page.Data, dataSize, throwOnEndOfStream: false) < dataSize)
            return null;

        return page;
    }

    /// <summary>
    /// Recomputes the page checksum and compares it with the one stored in the file.
    /// </summary>
    public bool VerifyChecksum()
    {
        Span<byte> header = stackalloc byte[MaxHeaderSize];
        return WriteHeader(header) == Checksum;
    }

    public void Write(Stream stream)
    {
        // The header and the data are written separately: copying the data, up to 64 KB, into one buffer
        // first would only cost an allocation and a copy per page.
        Span<byte> buffer = stackalloc byte[MaxHeaderSize];
        var header = buffer[..(FixedHeaderSize + SegmentTable.Length)];
        BinaryPrimitives.WriteUInt32LittleEndian(header[ChecksumOffset..], WriteHeader(header));
        stream.Write(header);
        stream.Write(Data);
    }

    public byte[] Serialize()
    {
        var headerSize = FixedHeaderSize + SegmentTable.Length;
        var result = new byte[headerSize + Data.Length];
        var crc = WriteHeader(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(ChecksumOffset), crc);
        Data.CopyTo(result, headerSize);

        return result;
    }

    /// <summary>
    /// Writes the page header with the checksum field zeroed, which is what the checksum is computed over, and
    /// returns the checksum of the whole page.
    /// </summary>
    private uint WriteHeader(Span<byte> destination)
    {
        // Magic
        destination[0] = (byte)'O';
        destination[1] = (byte)'g';
        destination[2] = (byte)'g';
        destination[3] = (byte)'S';
        destination[4] = Version;
        destination[5] = HeaderType;
        BinaryPrimitives.WriteInt64LittleEndian(destination[6..], GranulePosition);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[14..], SerialNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[18..], PageSequenceNumber);

        // Checksum field stays zero: it is not part of its own computation.
        BinaryPrimitives.WriteUInt32LittleEndian(destination[ChecksumOffset..], 0);
        destination[26] = (byte)SegmentTable.Length;
        SegmentTable.CopyTo(destination[FixedHeaderSize..]);

        var crc = OggCrc32.Compute(destination[..(FixedHeaderSize + SegmentTable.Length)]);
        return OggCrc32.Update(crc, Data);
    }
}
