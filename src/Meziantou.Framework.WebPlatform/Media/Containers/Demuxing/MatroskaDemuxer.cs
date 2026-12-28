using System.Buffers.Binary;

namespace Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;

/// <summary>
/// The demuxer of the Matroska and WebM files (RFC 9559). The elements are read in the order of the file: the segment and
/// the clusters are entered rather than read whole, so the files of unknown size (live streams) are read as they arrive.
/// </summary>
internal sealed class MatroskaDemuxer : MediaDemuxer
{
    private const uint EbmlHeaderId = 0x1A45DFA3;
    private const uint SegmentId = 0x18538067;
    private const uint ClusterId = 0x1F43B675;
    private const uint InfoId = 0x1549A966;
    private const uint TracksId = 0x1654AE6B;
    private const uint TimecodeId = 0xE7;
    private const uint SimpleBlockId = 0xA3;
    private const uint BlockGroupId = 0xA0;
    private const uint BlockId = 0xA1;
    private const uint BlockDurationId = 0x9B;
    private const uint ReferenceBlockId = 0xFB;
    private const int MaxElementSize = 256 * 1024 * 1024;

    private readonly Dictionary<long, long> _defaultDurations = [];
    private long _position;
    private long _timecodeScale = 1_000_000;
    private long _clusterTimecode;
    private bool _hasSegment;

    public override string Container => "webm";

    protected override void Parse()
    {
        var data = Content.Span;
        while (true)
        {
            if (_position >= data.Length)
            {
                if (IsContentComplete)
                {
                    IsIndexComplete = true;
                    HasTracks |= Tracks.Count > 0;
                }

                return;
            }

            var position = (int)_position;
            if (!TryReadId(data, ref position, out var id) || !TryReadSize(data, ref position, out var size))
            {
                if (IsContentComplete)
                    throw new InvalidDataException("An element header is invalid");

                return;
            }

            var headerEnd = position;
            switch (id)
            {
                case SegmentId:
                    _hasSegment = true;
                    _position = headerEnd;
                    continue;

                case ClusterId:
                    if (!HasTracks)
                        throw new InvalidDataException("A cluster precedes the tracks");

                    _clusterTimecode = 0;
                    _position = headerEnd;
                    continue;
            }

            if (size is null)
                throw new InvalidDataException("An element of unknown size cannot be skipped");

            if (size.Value > MaxElementSize && id is InfoId or TracksId or SimpleBlockId or BlockGroupId or TimecodeId)
                throw new InvalidDataException("An element is too large");

            var end = headerEnd + size.Value;
            var needsContent = id is EbmlHeaderId or InfoId or TracksId or TimecodeId or SimpleBlockId or BlockGroupId;
            if (needsContent && end > data.Length)
            {
                if (IsContentComplete)
                    throw new InvalidDataException("An element is truncated");

                return;
            }

            if (needsContent)
            {
                var content = data[headerEnd..(int)end];
                switch (id)
                {
                    case EbmlHeaderId:
                        break;

                    case InfoId:
                        ParseInfo(content);
                        break;

                    case TracksId:
                        if (!_hasSegment)
                            throw new InvalidDataException("The tracks are not in a segment");

                        if (!HasTracks)
                        {
                            ParseTracks(content);
                            HasTracks = true;
                        }

                        break;

                    case TimecodeId:
                        _clusterTimecode = (long)Math.Min(ReadUnsigned(content), long.MaxValue / 4);
                        break;

                    case SimpleBlockId:
                        if (HasTracks)
                        {
                            ParseBlock(content, headerEnd, isSimpleBlock: true, isKey: false, duration: null);
                        }

                        break;

                    case BlockGroupId:
                        if (HasTracks)
                        {
                            ParseBlockGroup(content, headerEnd);
                        }

                        break;
                }
            }

            _position = end;
        }
    }

    private void ParseInfo(ReadOnlySpan<byte> info)
    {
        double? duration = null;
        foreach (var (id, offset, length) in ReadChildren(info))
        {
            var content = info.Slice(offset, length);
            switch (id)
            {
                case 0x2AD7B1:
                    var scale = ReadUnsigned(content);
                    _timecodeScale = scale is > 0 and <= 1_000_000_000 ? (long)scale : 1_000_000;
                    break;

                case 0x4489:
                    duration = ReadFloat(content);
                    break;
            }
        }

        if (duration is { } value && double.IsFinite(value) && value >= 0)
        {
            Duration = (long)Math.Min(value * _timecodeScale / 1000, long.MaxValue / 2);
        }
    }

    private void ParseTracks(ReadOnlySpan<byte> tracks)
    {
        foreach (var (id, offset, length) in ReadChildren(tracks))
        {
            if (id == 0xAE)
            {
                ParseTrackEntry(tracks.Slice(offset, length));
            }
        }
    }

    private void ParseTrackEntry(ReadOnlySpan<byte> entry)
    {
        long number = 0;
        ulong type = 0;
        string codecId = "";
        byte[]? codecPrivate = null;
        long defaultDuration = 0;
        int width = 0, height = 0, channels = 1, bitDepth = 0, bitsPerChannel = 0;
        double sampleRate = 8000;
        var isEncrypted = false;
        foreach (var (id, offset, length) in ReadChildren(entry))
        {
            var content = entry.Slice(offset, length);
            switch (id)
            {
                case 0xD7:
                    number = (long)Math.Min(ReadUnsigned(content), long.MaxValue);
                    break;
                case 0x83:
                    type = ReadUnsigned(content);
                    break;
                case 0x86:
                    codecId = System.Text.Encoding.ASCII.GetString(content).TrimEnd('\0');
                    break;
                case 0x63A2:
                    codecPrivate = content.ToArray();
                    break;
                case 0x23E383:
                    defaultDuration = (long)Math.Min(ReadUnsigned(content), long.MaxValue / 2);
                    break;
                case 0x6D80:
                    isEncrypted = true;
                    break;
                case 0xE0:
                    foreach (var (videoId, videoOffset, videoLength) in ReadChildren(content))
                    {
                        var value = content.Slice(videoOffset, videoLength);
                        switch (videoId)
                        {
                            case 0xB0:
                                width = (int)Math.Min(ReadUnsigned(value), 65535);
                                break;
                            case 0xBA:
                                height = (int)Math.Min(ReadUnsigned(value), 65535);
                                break;
                            case 0x55B0:
                                foreach (var (colourId, colourOffset, colourLength) in ReadChildren(value))
                                {
                                    if (colourId == 0x55B2)
                                    {
                                        bitsPerChannel = (int)Math.Min(ReadUnsigned(value.Slice(colourOffset, colourLength)), 16);
                                    }
                                }

                                break;
                        }
                    }

                    break;
                case 0xE1:
                    foreach (var (audioId, audioOffset, audioLength) in ReadChildren(content))
                    {
                        var value = content.Slice(audioOffset, audioLength);
                        switch (audioId)
                        {
                            case 0xB5:
                                sampleRate = ReadFloat(value);
                                break;
                            case 0x9F:
                                channels = (int)Math.Min(ReadUnsigned(value), 255);
                                break;
                            case 0x6264:
                                bitDepth = (int)Math.Min(ReadUnsigned(value), 64);
                                break;
                        }
                    }

                    break;
            }
        }

        if (number == 0 || type is not (1 or 2) || FindTrack(number) is not null)
            return;

        var isVideo = type == 1;
        string? codec = null;
        byte[]? description = null;
        if (!isEncrypted)
        {
            switch (codecId)
            {
                case "V_VP8":
                    codec = "vp8";
                    break;
                case "V_VP9":
                    codec = CodecConfigurations.Vp9FromMatroska(codecPrivate, bitsPerChannel);
                    break;
                case "V_AV1":
                    codec = codecPrivate is null ? "av01.0.08M.08" : CodecConfigurations.Av1(codecPrivate);
                    description = codecPrivate;
                    break;
                case "V_MPEG4/ISO/AVC":
                    codec = codecPrivate is null ? null : CodecConfigurations.Avc("avc1", codecPrivate);
                    description = codecPrivate;
                    break;
                case "V_MPEGH/ISO/HEVC":
                    codec = codecPrivate is null ? null : CodecConfigurations.Hevc("hvc1", codecPrivate);
                    description = codecPrivate;
                    break;
                case "A_OPUS":
                    codec = "opus";
                    description = codecPrivate;
                    sampleRate = 48000;
                    break;
                case "A_VORBIS":
                    codec = codecPrivate is null ? null : "vorbis";
                    description = codecPrivate;
                    break;
                case "A_FLAC":
                    codec = codecPrivate is { Length: >= 42 } ? "flac" : null;
                    description = codecPrivate;
                    break;
                case "A_AAC" or "A_AAC/MPEG4/LC" or "A_AAC/MPEG2/LC":
                    codec = codecPrivate is null ? "mp4a.40.2" : CodecConfigurations.Aac(codecPrivate);
                    description = codecPrivate;
                    break;
                case "A_MPEG/L3":
                    codec = "mp3";
                    break;
                case "A_PCM/INT/LIT":
                    codec = CodecConfigurations.Pcm(isFloat: false, bitDepth);
                    break;
                case "A_PCM/FLOAT/IEEE":
                    codec = CodecConfigurations.Pcm(isFloat: true, bitDepth);
                    break;
            }
        }

        if (defaultDuration > 0)
        {
            _defaultDurations[number] = defaultDuration;
        }

        AddTrack(new MediaDemuxedTrack(number, isVideo, codec ?? "", codec is null ? null : description)
        {
            CodedWidth = width,
            CodedHeight = height,
            SampleRate = double.IsFinite(sampleRate) && sampleRate is > 0 and < 10_000_000 ? (int)sampleRate : 0,
            ChannelCount = channels,
            Duration = Duration,
        });
    }

    private void ParseBlockGroup(ReadOnlySpan<byte> group, long groupOffset)
    {
        var blockOffset = -1;
        var blockLength = 0;
        var hasReference = false;
        long? duration = null;
        foreach (var (id, offset, length) in ReadChildren(group))
        {
            switch (id)
            {
                case BlockId:
                    blockOffset = offset;
                    blockLength = length;
                    break;
                case ReferenceBlockId:
                    hasReference = true;
                    break;
                case BlockDurationId:
                    duration = (long)Math.Min(ReadUnsigned(group.Slice(offset, length)), long.MaxValue / 4);
                    break;
            }
        }

        if (blockOffset >= 0)
        {
            ParseBlock(group.Slice(blockOffset, blockLength), groupOffset + blockOffset, isSimpleBlock: false, isKey: !hasReference, duration);
        }
    }

    private void ParseBlock(ReadOnlySpan<byte> block, long blockOffset, bool isSimpleBlock, bool isKey, long? duration)
    {
        var position = 0;
        if (!TryReadSize(block, ref position, out var trackNumber) || trackNumber is null || position + 3 > block.Length)
            throw new InvalidDataException("A block is invalid");

        var track = FindTrack(trackNumber.Value);
        if (track is not { Codec.Length: > 0 })
            return;

        var relativeTimecode = BinaryPrimitives.ReadInt16BigEndian(block[position..]);
        var flags = block[position + 2];
        position += 3;
        if (isSimpleBlock)
        {
            isKey = (flags & 0x80) != 0;
        }

        var frames = ReadLacedFrames(block, position, (flags >> 1) & 3);
        var timestamp = ToMicroseconds(_clusterTimecode + relativeTimecode);
        _defaultDurations.TryGetValue(track.Id, out var defaultDuration);
        var frameDuration = duration is { } blockDuration ? ToMicroseconds(blockDuration) / frames.Count : defaultDuration / 1000;
        foreach (var (offset, length) in frames)
        {
            // Without a duration, the frames of a lace get the duration of their content, so that they have their own timestamps
            var packetDuration = frameDuration == 0 && !track.IsVideo && frames.Count > 1 ? CodecConfigurations.AudioPacketDuration(track, block.Slice(offset, length)) : frameDuration;
            AddPacket(track.Id, blockOffset + offset, length, timestamp, packetDuration, isKey);
            timestamp += packetDuration;
        }
    }

    private static List<(int Offset, int Length)> ReadLacedFrames(ReadOnlySpan<byte> block, int position, int lacing)
    {
        if (lacing == 0)
            return [(position, block.Length - position)];

        if (position >= block.Length)
            throw new InvalidDataException("A laced block is truncated");

        var count = block[position++] + 1;
        var sizes = new int[count];
        switch (lacing)
        {
            case 1:
                // Xiph lacing
                for (var i = 0; i < count - 1; i++)
                {
                    var size = 0;
                    byte value;
                    do
                    {
                        if (position >= block.Length)
                            throw new InvalidDataException("A laced block is truncated");

                        value = block[position++];
                        size += value;
                    }
                    while (value == 255);
                    sizes[i] = size;
                }

                break;

            case 3:
                // EBML lacing: the first size, then signed differences
                if (!TryReadSize(block, ref position, out var first) || first is null or > int.MaxValue)
                    throw new InvalidDataException("A laced block is invalid");

                sizes[0] = (int)first.Value;
                for (var i = 1; i < count - 1; i++)
                {
                    var start = position;
                    if (!TryReadSize(block, ref position, out var raw) || raw is null)
                        throw new InvalidDataException("A laced block is invalid");

                    var length = position - start;
                    var difference = raw.Value - ((1L << ((7 * length) - 1)) - 1);
                    var size = sizes[i - 1] + difference;
                    if (size is < 0 or > int.MaxValue)
                        throw new InvalidDataException("A laced block is invalid");

                    sizes[i] = (int)size;
                }

                break;
        }

        var remaining = block.Length - position;
        if (lacing == 2)
        {
            if (remaining % count != 0)
                throw new InvalidDataException("A laced block is invalid");

            Array.Fill(sizes, remaining / count);
        }
        else
        {
            long total = 0;
            for (var i = 0; i < count - 1; i++)
            {
                total += sizes[i];
            }

            if (total > remaining)
                throw new InvalidDataException("A laced block is truncated");

            sizes[count - 1] = (int)(remaining - total);
        }

        var result = new List<(int, int)>(count);
        foreach (var size in sizes)
        {
            // As in libwebm: a few bytes would else give 256 packets
            if (size == 0)
                throw new InvalidDataException("A laced block has an empty frame");

            result.Add((position, size));
            position += size;
        }

        return result;
    }

    private long ToMicroseconds(long timecode) => (long)Math.Round(timecode * (double)_timecodeScale / 1000, MidpointRounding.AwayFromZero);

    private static List<(uint Id, int Offset, int Length)> ReadChildren(ReadOnlySpan<byte> content)
    {
        var result = new List<(uint, int, int)>();
        var position = 0;
        while (position < content.Length)
        {
            if (!TryReadId(content, ref position, out var id) || !TryReadSize(content, ref position, out var size) || size is null || size.Value > content.Length - position)
                break;

            result.Add((id, position, (int)size.Value));
            position += (int)size.Value;
        }

        return result;
    }

    private static bool TryReadId(ReadOnlySpan<byte> data, ref int position, out uint id)
    {
        id = 0;
        if (position >= data.Length)
            return false;

        var first = data[position];
        var length = first switch
        {
            >= 0x80 => 1,
            >= 0x40 => 2,
            >= 0x20 => 3,
            >= 0x10 => 4,
            _ => 0,
        };
        if (length == 0)
            throw new InvalidDataException("An element identifier is invalid");

        if (position + length > data.Length)
            return false;

        for (var i = 0; i < length; i++)
        {
            id = (id << 8) | data[position + i];
        }

        position += length;
        return true;
    }

    /// <summary>Reads a variable-size integer (the size of an element, the track number of a block): null for the reserved "unknown" value.</summary>
    private static bool TryReadSize(ReadOnlySpan<byte> data, ref int position, out long? value)
    {
        value = null;
        if (position >= data.Length)
            return false;

        var first = data[position];
        if (first == 0)
            throw new InvalidDataException("A variable-size integer is invalid");

        var length = System.Numerics.BitOperations.LeadingZeroCount((uint)first) - 23;
        if (position + length > data.Length)
            return false;

        ulong result = (ulong)(first & (0xFF >> length));
        var allOnes = result == (ulong)(0xFF >> length);
        for (var i = 1; i < length; i++)
        {
            var next = data[position + i];
            result = (result << 8) | next;
            allOnes &= next == 0xFF;
        }

        position += length;
        if (!allOnes)
        {
            if (result > long.MaxValue / 2)
                throw new InvalidDataException("A variable-size integer is too large");

            value = (long)result;
        }

        return true;
    }

    private static ulong ReadUnsigned(ReadOnlySpan<byte> content)
    {
        ulong result = 0;
        foreach (var value in content.Length > 8 ? content[^8..] : content)
        {
            result = (result << 8) | value;
        }

        return result;
    }

    private static double ReadFloat(ReadOnlySpan<byte> content) => content.Length switch
    {
        4 => BinaryPrimitives.ReadSingleBigEndian(content),
        8 => BinaryPrimitives.ReadDoubleBigEndian(content),
        _ => double.NaN,
    };
}
