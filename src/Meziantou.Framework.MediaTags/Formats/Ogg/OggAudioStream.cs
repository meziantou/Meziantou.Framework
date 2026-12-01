using System.Buffers;
using System.Buffers.Binary;

namespace Meziantou.Framework.MediaTags.Formats.Ogg;

/// <summary>Follows the pages of a logical Opus or Vorbis stream to compute its duration.</summary>
internal sealed class OggAudioStream
{
    private const int OpusSampleRate = 48_000;

    private readonly bool _isOpus;
    private readonly ArrayBufferWriter<byte> _headerPacket = new();
    private readonly byte[] _packetStart = new byte[2];
    private int _packetLength;
    private int _packetIndex;
    private int _preSkip;
    private int _sampleRate;
    private int _shortBlockSize;
    private int _longBlockSize;
    private bool[]? _longBlockModes;
    private int _previousBlockSize;
    private long _samples;
    private bool _areSamplesKnown = true;
    private bool _hasAudioPacket;
    private long _startGranule;

    private OggAudioStream(uint serialNumber, bool isOpus)
    {
        SerialNumber = serialNumber;
        _isOpus = isOpus;
    }

    public uint SerialNumber { get; }

    /// <summary>Gets or sets the granule position of the last page.</summary>
    public long LastGranule { get; set; } = -1;

    /// <summary>Gets whether the position of the first sample is known, after which the content of the pages is not needed.</summary>
    public bool IsStartKnown { get; private set; }

    private int HeaderPacketCount => _isOpus ? 2 : 3;

    public static OggAudioStream? TryCreate(OggPage firstPage, bool isOpus)
        => firstPage.Data.AsSpan().StartsWith(isOpus ? "OpusHead"u8 : "\u0001vorbis"u8) ? new OggAudioStream(firstPage.SerialNumber, isOpus) : null;

    public void AddPage(OggPage page)
    {
        if (page.GranulePosition >= 0)
            LastGranule = page.GranulePosition;

        if (IsStartKnown)
            return;

        var offset = 0;
        foreach (var segmentLength in page.SegmentTable)
        {
            AppendToPacket(page.Data.AsSpan(offset, segmentLength));
            offset += segmentLength;
            if (segmentLength < 255)
                EndPacket();
        }

        // The granule position of a page is the position of the end of the last packet that ends on it.
        if (_hasAudioPacket && page.GranulePosition >= 0)
        {
            // A negative start is the end of the stream being cut off in its first page.
            _startGranule = _areSamplesKnown ? Math.Max(0, page.GranulePosition - _samples) : 0;
            IsStartKnown = true;
        }
    }

    public double? GetSeconds()
    {
        if (_sampleRate <= 0 || LastGranule < 0)
            return null;

        // Both are positive, so this cannot overflow.
        var samples = LastGranule - _startGranule - _preSkip;
        return samples > 0 ? samples / (double)_sampleRate : null;
    }

    private void AppendToPacket(ReadOnlySpan<byte> data)
    {
        for (var i = 0; _packetLength + i < _packetStart.Length && i < data.Length; i++)
        {
            _packetStart[_packetLength + i] = data[i];
        }

        // The comment packet can hold artwork, and is not needed.
        if (_packetIndex == 0 || (_packetIndex == 2 && !_isOpus))
            _headerPacket.Write(data);

        _packetLength = (int)Math.Min(int.MaxValue, (long)_packetLength + data.Length);
    }

    private void EndPacket()
    {
        var header = _headerPacket.WrittenSpan;
        if (_packetIndex == 0)
        {
            ReadIdentification(header);
        }
        else if (_packetIndex == 2 && !_isOpus)
        {
            _longBlockModes = ReadVorbisModes(header);
        }
        else if (_packetIndex >= HeaderPacketCount)
        {
            _hasAudioPacket = true;
            AddAudioPacket();
        }

        if (_packetIndex < HeaderPacketCount)
            _packetIndex++;

        _headerPacket.ResetWrittenCount();
        _packetLength = 0;
        _packetStart.AsSpan().Clear();
    }

    private void ReadIdentification(ReadOnlySpan<byte> packet)
    {
        if (_isOpus)
        {
            if (packet.Length < 12)
                return;

            _sampleRate = OpusSampleRate;
            _preSkip = BinaryPrimitives.ReadUInt16LittleEndian(packet[10..]);
        }
        else if (packet.Length >= 29)
        {
            var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(packet[12..]);
            _sampleRate = sampleRate <= int.MaxValue ? (int)sampleRate : 0;
            _shortBlockSize = 1 << (packet[28] & 0x0F);
            _longBlockSize = 1 << (packet[28] >> 4);
        }
    }

    private void AddAudioPacket()
    {
        if (_isOpus)
        {
            var samples = GetOpusPacketSamples();
            _samples += samples ?? 0;
            _areSamplesKnown &= samples is not null;
            return;
        }

        if (_longBlockModes is null)
        {
            _areSamplesKnown = false;
            return;
        }

        // The first bit of an audio packet is 0, and the mode follows. Another packet decodes to nothing.
        if (_packetLength == 0 || (_packetStart[0] & 1) != 0)
            return;

        var modeBits = 32 - int.LeadingZeroCount(_longBlockModes.Length - 1);
        var mode = (_packetStart[0] >> 1) & ((1 << modeBits) - 1);
        if (mode >= _longBlockModes.Length)
            return;

        // A block overlaps the previous one, so the first block only primes the decoder.
        var blockSize = _longBlockModes[mode] ? _longBlockSize : _shortBlockSize;
        if (_previousBlockSize > 0)
            _samples += (_previousBlockSize + blockSize) / 4;

        _previousBlockSize = blockSize;
    }

    /// <summary>Gets the number of samples at 48 kHz of an Opus packet (RFC 6716, section 3.1).</summary>
    private int? GetOpusPacketSamples()
    {
        if (_packetLength == 0)
            return null;

        var configuration = _packetStart[0] >> 3;
        var frameSamples = configuration switch
        {
            < 12 => (configuration & 3) == 3 ? 2880 : 480 << (configuration & 3), // SILK: 10, 20, 40 and 60 ms
            < 16 => 480 << (configuration & 1), // Hybrid: 10 and 20 ms
            _ => 120 << (configuration & 3), // CELT: 2.5, 5, 10 and 20 ms
        };

        return (_packetStart[0] & 3) switch
        {
            0 => frameSamples,
            1 or 2 => frameSamples * 2,
            _ when _packetLength >= 2 => frameSamples * (_packetStart[1] & 0x3F),
            _ => null,
        };
    }

    /// <summary>Gets whether each mode of a Vorbis setup packet uses long blocks.</summary>
    /// <remarks>
    /// The modes are the last part of the packet, after variable-length codebooks. They are read from the end: each one is a
    /// block flag, two zero 16-bit types and an 8-bit mapping, and a 6-bit count precedes the first one.
    /// </remarks>
    private static bool[]? ReadVorbisModes(ReadOnlySpan<byte> packet)
    {
        const int ModeBits = 1 + 16 + 16 + 8;

        var position = (packet.Length * 8) - 1;
        while (position >= 0 && ReadBits(packet, position, 1) == 0)
        {
            position--;
        }

        // The last set bit is the framing bit.
        var flags = new List<bool>();
        bool[]? result = null;
        while (flags.Count < 64 && position - ModeBits - 6 >= 56)
        {
            position -= ModeBits;
            if (ReadBits(packet, position + 1, 16) != 0 || ReadBits(packet, position + 17, 16) != 0 || ReadBits(packet, position + 33, 8) > 63)
                break;

            flags.Insert(0, ReadBits(packet, position, 1) != 0);
            if (ReadBits(packet, position - 6, 6) + 1 == flags.Count)
                result = [.. flags];
        }

        return result;
    }

    private static int ReadBits(ReadOnlySpan<byte> data, int position, int count)
    {
        var value = 0;
        for (var i = 0; i < count; i++)
        {
            value |= ((data[(position + i) / 8] >> ((position + i) % 8)) & 1) << i;
        }

        return value;
    }
}
