// The lzip format (https://www.nongnu.org/lzip/manual/lzip_manual.html#File-format).
using System.Buffers.Binary;
using System.IO.Hashing;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Decodes lzip data: one or more members, each made of a header, LZMA data that ends with an end marker, and a trailer
/// with the CRC32 and the size of the data and the size of the member. Data after the last member that does not start
/// with the magic bytes of a member is ignored, like lzip does.
/// </summary>
internal sealed class LZipReader : LzmaInputDecoderStream
{
    public const int HeaderSize = 6;
    public const int TrailerSize = 20;

    private readonly Crc32 _crc = new();
    private LzmaDecoderStream? _member;
    private long _memberStart;
    private long _dataSize;
    private bool _firstMember = true;
    private bool _end;
    private bool _disposed;
    private readonly long _maxMemoryUsage;

    public LZipReader(LzmaInputBuffer input, long maxMemoryUsage)
        : base(input)
    {
        _maxMemoryUsage = maxMemoryUsage;
    }

    /// <summary>Gets the magic bytes of a member.</summary>
    public static ReadOnlySpan<byte> Magic => "LZIP"u8;

    /// <summary>Decodes the dictionary size of the header, or returns 0 when it is invalid.</summary>
    public static uint DecodeDictionarySize(byte value)
    {
        var log = value & 0x1F;
        if (log is < 12 or > 29)
            return 0;

        var size = 1u << log;
        size -= (size / 16) * (uint)(value >> 5);
        return size is < LzmaConstants.MinDictionarySize or > (1u << 29) ? 0 : size;
    }

    /// <summary>Encodes the smallest dictionary size of a header that is at least <paramref name="dictionarySize"/>.</summary>
    public static byte EncodeDictionarySize(int dictionarySize)
    {
        var best = 0u;
        byte bestValue = 0;
        for (var log = 12; log <= 29; log++)
        {
            for (var fraction = 0; fraction < 8; fraction++)
            {
                var value = (byte)(log | (fraction << 5));
                var size = DecodeDictionarySize(value);
                if (size >= (uint)dictionarySize && (best == 0 || size < best))
                {
                    best = size;
                    bestValue = value;
                }
            }
        }

        return bestValue;
    }

    internal override int Decode(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        while (true)
        {
            if (_member is not null)
            {
                var read = _member.Decode(buffer);
                if (read > 0)
                {
                    _crc.Append(buffer[..read]);
                    _dataSize += read;
                    return read;
                }

                if (read == NeedsInput || !Input.IsBuffered(TrailerSize))
                    return NeedsInput;

                EndMember();
                continue;
            }

            if (_end)
                return 0;

            if (!_firstMember)
            {
                if (!Input.IsBuffered(Magic.Length))
                    return NeedsInput;

                // A member follows, or the data ends (trailing data that is not a member is ignored)
                if (!Input.AvailableSpan.StartsWith(Magic))
                {
                    _end = true;
                    return 0;
                }
            }

            if (!Input.IsBuffered(HeaderSize))
                return NeedsInput;

            StartMember();
        }
    }

    private void StartMember()
    {
        _memberStart = Input.TotalConsumed;
        var header = Input.ReadExactly(HeaderSize);
        if (!header.StartsWith(Magic))
            throw new InvalidDataException("The data is not in the lzip format.");

        if (header[4] != 1)
            throw new InvalidDataException("The lzip version is not supported.");

        var dictionarySize = DecodeDictionarySize(header[5]);
        if (dictionarySize == 0)
            throw new InvalidDataException("The lzip data is corrupt: the dictionary size is invalid.");

        _member = new LzmaDecoderStream(Input, lc: 3, lp: 0, pb: 2, dictionarySize, outputLength: -1, _maxMemoryUsage);
        _firstMember = false;
        _crc.Reset();
        _dataSize = 0;
    }

    private void EndMember()
    {
        _member!.Dispose();
        _member = null;
        var trailer = Input.ReadExactly(TrailerSize);
        if (BinaryPrimitives.ReadUInt32LittleEndian(trailer) != _crc.GetCurrentHashAsUInt32())
            throw new InvalidDataException("The lzip data is corrupt: the CRC32 does not match the data.");

        if (BinaryPrimitives.ReadUInt64LittleEndian(trailer[4..]) != (ulong)_dataSize)
            throw new InvalidDataException("The lzip data is corrupt: the data size does not match the data.");

        if (BinaryPrimitives.ReadUInt64LittleEndian(trailer[12..]) != (ulong)(Input.TotalConsumed - _memberStart))
            throw new InvalidDataException("The lzip data is corrupt: the member size does not match the member.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _member?.Dispose();
        }

        base.Dispose(disposing);
    }
}
