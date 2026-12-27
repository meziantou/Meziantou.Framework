using System.Buffers.Binary;

namespace Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;

internal enum AudioStreamFormat
{
    MpegAudio,
    Adts,
    Flac,
    Wav,
}

/// <summary>
/// The demuxer of the audio files that are a sequence of frames: MP3 (and MP1, MP2), ADTS (AAC), FLAC, and WAV (whose
/// samples are cut in packets of 4096 frames). The resource has one track, of identifier 1.
/// </summary>
internal sealed class AudioStreamDemuxer(AudioStreamFormat format) : MediaDemuxer
{
    private const int TrackId = 1;
    private const int WavPacketFrames = 4096;
    private const int MaxFrameSearch = 65536;

    /// <summary>The largest size of a FLAC frame header: the sync code and the codes (4), the coded number (7), the block size (2), the sample rate (2), the CRC (1).</summary>
    private const int MaxFlacFrameHeaderSize = 16;
    private static readonly int[] AdtsSampleRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

    private long _position;
    private long _samples;
    private int _sampleRate;
    private int _flacBlockSize;
    private long _dataEnd = long.MaxValue;
    private int _wavFrameSize;

    // The offset from the position where the search of the next frame continues: the bytes before it have no frame
    private int _searchOffset;

    /// <summary>Gets the number of bytes read to find the frames that no header gives the position of.</summary>
    internal long SearchedLength { get; private set; }

    public override string Container => format switch
    {
        AudioStreamFormat.MpegAudio => "mp3",
        AudioStreamFormat.Adts => "aac",
        AudioStreamFormat.Flac => "flac",
        _ => "wav",
    };

    /// <summary>Recognizes the container of a file that starts with an ID3v2 tag.</summary>
    public static string? SniffAfterId3(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10)
            return null;

        var tagEnd = 10 + ReadSynchsafe(data[6..]) + ((data[5] & 0x10) != 0 ? 10 : 0);
        if (tagEnd >= data.Length)
            return "mp3";

        return SniffFrames(data[tagEnd..]) ?? (data[tagEnd..].StartsWith("fLaC"u8) ? "flac" : "mp3");
    }

    /// <summary>Recognizes an MP3 or ADTS stream: a frame header followed by a second one.</summary>
    public static string? SniffFrames(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF)
            return null;

        if ((data[1] & 0xF6) == 0xF0 && ReadAdtsFrameLength(data) is { } adtsLength)
            return adtsLength + 2 > data.Length || (data[adtsLength] == 0xFF && (data[adtsLength + 1] & 0xF6) == 0xF0) ? "aac" : null;

        if (ReadMpegHeader(data) is { } mpeg)
            return mpeg.FrameLength + 2 > data.Length || (data[mpeg.FrameLength] == 0xFF && (data[mpeg.FrameLength + 1] & 0xE0) == 0xE0) ? "mp3" : null;

        return null;
    }

    protected override void Parse()
    {
        var data = Content.Span;
        if (!HasTracks)
        {
            var headerEnd = ReadHeader(data);
            if (headerEnd < 0)
                return;

            _position = headerEnd;
            HasTracks = true;
        }

        var limit = (int)Math.Min(data.Length, _dataEnd);
        while (_position < limit)
        {
            var remaining = data[(int)_position..limit];
            int length;
            switch (format)
            {
                case AudioStreamFormat.MpegAudio:
                    length = ReadMpegPacket(remaining);
                    break;

                case AudioStreamFormat.Adts:
                    length = ReadAdtsPacket(remaining);
                    break;

                case AudioStreamFormat.Flac:
                    length = ReadFlacPacket(remaining, isLast: IsContentComplete);
                    break;

                default:
                    length = ReadWavPacket(remaining);
                    break;
            }

            if (length <= 0)
                break;

            _position += length;
            _searchOffset = 0;
        }

        if (IsContentComplete && (_position >= limit || _position >= _dataEnd))
        {
            IsIndexComplete = true;
        }
    }

    /// <summary>Reads the header of the file and adds the track.</summary>
    /// <returns>The position of the first frame, or -1 when more data is needed.</returns>
    private int ReadHeader(ReadOnlySpan<byte> data)
    {
        var position = 0;
        if (format is AudioStreamFormat.MpegAudio or AudioStreamFormat.Adts or AudioStreamFormat.Flac && data.Length >= 10 && data[..3].SequenceEqual("ID3"u8))
        {
            position = 10 + ReadSynchsafe(data[6..]) + ((data[5] & 0x10) != 0 ? 10 : 0);
        }

        if (position + 16 > data.Length)
            return IsContentComplete ? throw new InvalidDataException("The file has no audio frame") : -1;

        switch (format)
        {
            case AudioStreamFormat.MpegAudio:
                var start = FindMpegFrame(data, position, position + MaxFrameSearch);
                if (start < 0)
                    return IsContentComplete ? throw new InvalidDataException("The file has no MPEG audio frame") : -1;

                var header = ReadMpegHeader(data[start..])!.Value;
                _sampleRate = header.SampleRate;
                var frames = ReadXingFrameCount(data[start..], header);
                if (frames is null && !IsContentComplete && start + header.FrameLength > data.Length)
                    return -1;

                AddTrack(new MediaDemuxedTrack(TrackId, IsVideo: false, header.Layer == 3 ? "mp3" : "", Description: null) { SampleRate = header.SampleRate, ChannelCount = header.Channels });
                if (frames is { } count)
                {
                    if (count > 0)
                    {
                        Duration = ToMicroseconds((long)count * header.SamplesPerFrame);
                    }

                    // The Xing / Info frame has no audio
                    return start + header.FrameLength;
                }

                return start;

            case AudioStreamFormat.Adts:
                if (ReadAdtsFrameLength(data[position..]) is null)
                    throw new InvalidDataException("The file has no ADTS frame");

                var config = CodecConfigurations.AudioSpecificConfigFromAdts(data[position..]);
                var (sampleRate, channels) = CodecConfigurations.ReadAudioSpecificConfig(config);
                _sampleRate = sampleRate;
                AddTrack(new MediaDemuxedTrack(TrackId, IsVideo: false, CodecConfigurations.Aac(config) ?? "", config) { SampleRate = sampleRate, ChannelCount = channels });
                return position;

            case AudioStreamFormat.Flac:
                return ReadFlacMetadata(data, position);

            default:
                return ReadWavHeader(data);
        }
    }

    private static int FindMpegFrame(ReadOnlySpan<byte> data, int position, int end)
    {
        for (var i = position; i + 4 <= data.Length && i < end; i++)
        {
            if (data[i] == 0xFF && ReadMpegHeader(data[i..]) is not null)
                return i;
        }

        return -1;
    }

    private int ReadMpegPacket(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return 0;

        if (ReadMpegHeader(data) is not { } header)
        {
            // A tag at the end of the file (ID3v1, APE), or garbage: the stream ends. The end of a resource that is not complete
            // may be the start of a frame
            if (!IsContentComplete && data.Length < 128 && !data[..3].SequenceEqual("TAG"u8))
                return 0;

            if (data[..3].SequenceEqual("TAG"u8) || data.Length < 128)
            {
                _dataEnd = _position;
                return 0;
            }

            var next = FindMpegFrame(data, Math.Max(1, _searchOffset), 1 + MaxFrameSearch);
            if (next > 0)
                return next;

            // A header has 4 bytes: the ones of the last bytes received may be cut
            SearchedLength += Math.Min(data.Length, 1 + MaxFrameSearch) - _searchOffset;
            _searchOffset = Math.Min(data.Length - 3, 1 + MaxFrameSearch);
            return IsContentComplete ? data.Length : 0;
        }

        if (header.FrameLength > data.Length)
            return IsContentComplete ? data.Length : 0;

        AddFrame(header.FrameLength, header.SamplesPerFrame, header.SampleRate);
        return header.FrameLength;
    }

    private int ReadAdtsPacket(ReadOnlySpan<byte> data)
    {
        if (data.Length < 7)
            return 0;

        if (ReadAdtsFrameLength(data) is not { } length)
        {
            _dataEnd = _position;
            return 0;
        }

        if (length > data.Length)
            return IsContentComplete ? data.Length : 0;

        var headerLength = (data[1] & 1) != 0 ? 7 : 9;
        var blocks = (data[6] & 3) + 1;
        var frameSamples = 1024 * blocks;
        var timestamp = ToMicroseconds(_samples);
        var duration = ToMicroseconds(_samples + frameSamples) - timestamp;
        AddPacket(TrackId, _position + headerLength, length - headerLength, timestamp, duration, isKey: true);
        _samples += frameSamples;
        return length;
    }

    private void AddFrame(int length, int samples, int sampleRate)
    {
        if (sampleRate != _sampleRate)
        {
            // A change of sample rate: the timestamps continue
            _samples = _samples * sampleRate / Math.Max(_sampleRate, 1);
            _sampleRate = sampleRate;
        }

        var timestamp = ToMicroseconds(_samples);
        var duration = ToMicroseconds(_samples + samples) - timestamp;
        AddPacket(TrackId, _position, length, timestamp, duration, isKey: true);
        _samples += samples;
    }

    private int ReadFlacMetadata(ReadOnlySpan<byte> data, int position)
    {
        if (!data[position..].StartsWith("fLaC"u8))
            throw new InvalidDataException("The file is not a FLAC file");

        var index = position + 4;
        byte[]? streamInfo = null;
        while (true)
        {
            if (index + 4 > data.Length)
                return IsContentComplete ? throw new InvalidDataException("The metadata blocks are truncated") : -1;

            var isLast = (data[index] & 0x80) != 0;
            var type = data[index] & 0x7F;
            var length = (data[index + 1] << 16) | (data[index + 2] << 8) | data[index + 3];
            if (index + 4 + length > data.Length)
                return IsContentComplete ? throw new InvalidDataException("A metadata block is truncated") : -1;

            if (type == 0 && length >= 34)
            {
                streamInfo = data.Slice(index + 4, 34).ToArray();
            }

            index += 4 + length;
            if (isLast)
                break;
        }

        if (streamInfo is null)
            throw new InvalidDataException("The file has no STREAMINFO block");

        var (sampleRate, channels, _) = CodecConfigurations.ReadFlacStreamInfo(streamInfo);
        if (sampleRate == 0)
            throw new InvalidDataException("The sample rate is invalid");

        _sampleRate = sampleRate;
        var totalSamples = ((long)(streamInfo[13] & 0xF) << 32) | BinaryPrimitives.ReadUInt32BigEndian(streamInfo.AsSpan(14));
        if (totalSamples > 0)
        {
            Duration = ToMicroseconds(totalSamples);
        }

        AddTrack(new MediaDemuxedTrack(TrackId, IsVideo: false, "flac", CodecConfigurations.FlacDescription(streamInfo)) { SampleRate = sampleRate, ChannelCount = channels });
        return index;
    }

    /// <summary>Reads a FLAC frame: from its header to the header of the next frame.</summary>
    private int ReadFlacPacket(ReadOnlySpan<byte> data, bool isLast)
    {
        if (ReadFlacFrameHeader(data) is not { } header)
        {
            // The end of a resource that is not complete may cut the frame header
            if (!isLast && data.Length < MaxFlacFrameHeaderSize)
                return 0;

            throw new InvalidDataException("A FLAC frame header is invalid");
        }

        // The next frame header: a sync code with a valid header
        var end = -1;
        var searchStart = Math.Max(_searchOffset, Math.Max(2, header.HeaderLength));
        for (var i = searchStart; i + 1 < data.Length; i++)
        {
            if (data[i] == 0xFF && (data[i + 1] & 0xFE) == 0xF8 && ReadFlacFrameHeader(data[i..]) is { } next && next.IsFixedBlockSize == header.IsFixedBlockSize)
            {
                end = i;
                break;
            }
        }

        SearchedLength += Math.Max(0, (end < 0 ? data.Length : end) - searchStart);
        if (end < 0)
        {
            if (!isLast)
            {
                // The end of the bytes received so far may cut a frame header
                _searchOffset = Math.Max(0, data.Length - MaxFlacFrameHeaderSize + 1);
                return 0;
            }

            end = data.Length;
        }

        long firstSample;
        if (header.IsFixedBlockSize)
        {
            _flacBlockSize = _flacBlockSize == 0 ? header.BlockSize : _flacBlockSize;
            firstSample = header.Number * _flacBlockSize;
        }
        else
        {
            firstSample = header.Number;
        }

        var timestamp = ToMicroseconds(firstSample);
        AddPacket(TrackId, _position, end, timestamp, ToMicroseconds(firstSample + header.BlockSize) - timestamp, isKey: true);
        _samples = firstSample + header.BlockSize;
        return end;
    }

    private static (bool IsFixedBlockSize, long Number, int BlockSize, int HeaderLength)? ReadFlacFrameHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6 || data[0] != 0xFF || (data[1] & 0xFE) != 0xF8)
            return null;

        var isFixed = (data[1] & 1) == 0;
        var blockSizeCode = data[2] >> 4;
        var sampleRateCode = data[2] & 0xF;
        if (blockSizeCode == 0 || sampleRateCode == 15 || (data[3] >> 4) > 10 || (data[3] & 1) != 0 || ((data[3] >> 1) & 7) is 3 or 7)
            return null;

        // The frame or sample number, coded like UTF-8
        var position = 4;
        var first = data[position++];
        var extra = first switch
        {
            < 0x80 => 0,
            >= 0xC0 and < 0xE0 => 1,
            >= 0xE0 and < 0xF0 => 2,
            >= 0xF0 and < 0xF8 => 3,
            >= 0xF8 and < 0xFC => 4,
            >= 0xFC and < 0xFE => 5,
            0xFE => 6,
            _ => -1,
        };
        if (extra < 0 || position + extra > data.Length)
            return null;

        long number = extra == 0 ? first : first & (0x7F >> (extra + 1));
        for (var i = 0; i < extra; i++)
        {
            var next = data[position++];
            if ((next & 0xC0) != 0x80)
                return null;

            number = (number << 6) | (uint)(next & 0x3F);
        }

        int blockSize;
        switch (blockSizeCode)
        {
            case 1:
                blockSize = 192;
                break;
            case >= 2 and <= 5:
                blockSize = 576 << (blockSizeCode - 2);
                break;
            case 6:
                if (position >= data.Length)
                    return null;

                blockSize = data[position++] + 1;
                break;
            case 7:
                if (position + 2 > data.Length)
                    return null;

                blockSize = BinaryPrimitives.ReadUInt16BigEndian(data[position..]) + 1;
                position += 2;
                break;
            default:
                blockSize = 256 << (blockSizeCode - 8);
                break;
        }

        position += sampleRateCode switch
        {
            12 => 1,
            13 or 14 => 2,
            _ => 0,
        };
        if (position >= data.Length)
            return null;

        // The CRC-8 of the header
        byte crc = 0;
        for (var i = 0; i < position; i++)
        {
            crc ^= data[i];
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (byte)((crc & 0x80) != 0 ? (crc << 1) ^ 0x07 : crc << 1);
            }
        }

        if (crc != data[position])
            return null;

        return (isFixed, number, blockSize, position + 1);
    }

    private int ReadWavHeader(ReadOnlySpan<byte> data)
    {
        var position = 12;
        string? codec = null;
        int channels = 0, sampleRate = 0;
        while (true)
        {
            // The position follows the lengths of the chunks: it can be close to int.MaxValue
            if ((long)position + 8 > data.Length)
                return IsContentComplete ? throw new InvalidDataException("The file has no data chunk") : -1;

            var id = data.Slice(position, 4);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 4)..]);
            if (id.SequenceEqual("data"u8))
            {
                if (codec is null || _wavFrameSize <= 0)
                    throw new InvalidDataException("The format of the samples is not supported");

                var start = position + 8;
                _dataEnd = length == 0xFFFFFFFF || data[..4].SequenceEqual("RF64"u8) ? long.MaxValue : start + (long)length;
                _sampleRate = sampleRate;
                AddTrack(new MediaDemuxedTrack(TrackId, IsVideo: false, codec, Description: null) { SampleRate = sampleRate, ChannelCount = channels });
                if (_dataEnd != long.MaxValue)
                {
                    Duration = ToMicroseconds(length / _wavFrameSize);
                }

                return start;
            }

            if (length > int.MaxValue - position - 9)
                throw new InvalidDataException("A chunk is too large");

            var chunkEnd = position + 8 + (int)length;
            if (id.SequenceEqual("fmt "u8))
            {
                if (chunkEnd > data.Length)
                    return IsContentComplete ? throw new InvalidDataException("The format chunk is truncated") : -1;

                if (length < 16)
                    throw new InvalidDataException("The format chunk is invalid");

                var chunk = data.Slice(position + 8, (int)length);
                var formatTag = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
                sampleRate = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]), int.MaxValue);
                var blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(chunk[12..]);
                var bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]);
                if (formatTag == 0xFFFE && chunk.Length >= 26)
                {
                    // WAVE_FORMAT_EXTENSIBLE: the format is the first 2 bytes of the sub-format GUID
                    formatTag = BinaryPrimitives.ReadUInt16LittleEndian(chunk[24..]);
                }

                codec = formatTag switch
                {
                    1 => CodecConfigurations.Pcm(isFloat: false, bitsPerSample),
                    3 => CodecConfigurations.Pcm(isFloat: true, bitsPerSample),
                    6 when bitsPerSample == 8 => "alaw",
                    7 when bitsPerSample == 8 => "ulaw",
                    _ => null,
                };
                _wavFrameSize = channels > 0 && blockAlign == channels * ((bitsPerSample + 7) / 8) ? blockAlign : 0;
                if (sampleRate <= 0)
                {
                    codec = null;
                }
            }

            position = chunkEnd + (int)(length & 1);
        }
    }

    private int ReadWavPacket(ReadOnlySpan<byte> data)
    {
        var available = data.Length / _wavFrameSize;
        if (available == 0)
            return IsContentComplete ? data.Length : 0;

        // A packet has 4096 frames, except the last one
        var frames = Math.Min(WavPacketFrames, available);
        if (frames < WavPacketFrames && !IsContentComplete && _position + data.Length < _dataEnd)
            return 0;

        AddFrame(frames * _wavFrameSize, frames, _sampleRate);
        return frames * _wavFrameSize;
    }

    private long ToMicroseconds(long samples) => _sampleRate <= 0 ? 0 : (long)Math.Round(samples * 1_000_000.0 / _sampleRate, MidpointRounding.AwayFromZero);

    private static int ReadSynchsafe(ReadOnlySpan<byte> data) => ((data[0] & 0x7F) << 21) | ((data[1] & 0x7F) << 14) | ((data[2] & 0x7F) << 7) | (data[3] & 0x7F);

    private static int? ReadAdtsFrameLength(ReadOnlySpan<byte> data)
    {
        if (data.Length < 7 || data[0] != 0xFF || (data[1] & 0xF6) != 0xF0 || ((data[2] >> 2) & 0xF) >= AdtsSampleRates.Length)
            return null;

        var length = ((data[3] & 3) << 11) | (data[4] << 3) | (data[5] >> 5);
        return length >= ((data[1] & 1) != 0 ? 7 : 9) ? length : null;
    }

    private static (int SampleRate, int Channels, int SamplesPerFrame, int FrameLength, int Layer)? ReadMpegHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || (data[1] & 0xE0) != 0xE0)
            return null;

        var version = (data[1] >> 3) & 3; // 0: MPEG 2.5, 2: MPEG 2, 3: MPEG 1
        var layerBits = (data[1] >> 1) & 3; // 1: layer III, 2: layer II, 3: layer I
        var bitrateIndex = data[2] >> 4;
        var rateIndex = (data[2] >> 2) & 3;
        if (version == 1 || layerBits == 0 || bitrateIndex is 0 or 15 || rateIndex == 3)
            return null;

        var layer = 4 - layerBits;
        int[] rates = [44100, 48000, 32000];
        var sampleRate = version switch
        {
            3 => rates[rateIndex],
            2 => rates[rateIndex] / 2,
            _ => rates[rateIndex] / 4,
        };
        int[][] bitrates =
        [
            [0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448], // MPEG 1, layer I
            [0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384], // MPEG 1, layer II
            [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320], // MPEG 1, layer III
            [0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256], // MPEG 2, layer I
            [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160], // MPEG 2, layers II and III
        ];
        var table = version == 3 ? layer - 1 : (layer == 1 ? 3 : 4);
        var bitrate = bitrates[table][bitrateIndex] * 1000;
        var padding = (data[2] >> 1) & 1;
        int samplesPerFrame;
        int frameLength;
        if (layer == 1)
        {
            samplesPerFrame = 384;
            frameLength = ((12 * bitrate / sampleRate) + padding) * 4;
        }
        else
        {
            samplesPerFrame = layer == 3 && version != 3 ? 576 : 1152;
            frameLength = (samplesPerFrame / 8 * bitrate / sampleRate) + padding;
        }

        var channels = (data[3] >> 6) == 3 ? 1 : 2;
        return frameLength < 4 ? null : (sampleRate, channels, samplesPerFrame, frameLength, layer);
    }

    /// <summary>Reads the number of frames of the Xing / Info header or of the VBRI header of the first frame, or null.</summary>
    private static int? ReadXingFrameCount(ReadOnlySpan<byte> frame, (int SampleRate, int Channels, int SamplesPerFrame, int FrameLength, int Layer) header)
    {
        if (header.Layer != 3)
            return null;

        // The Xing and VBRI headers are in the frame: the bytes after it are the next frames
        frame = frame[..Math.Min(frame.Length, header.FrameLength)];
        var isMpeg1 = header.SamplesPerFrame == 1152;
        var sideInfo = isMpeg1 ? (header.Channels == 1 ? 17 : 32) : (header.Channels == 1 ? 9 : 17);
        var offset = 4 + sideInfo;
        if (frame.Length >= offset + 12 && (frame.Slice(offset, 4).SequenceEqual("Xing"u8) || frame.Slice(offset, 4).SequenceEqual("Info"u8)))
        {
            var flags = BinaryPrimitives.ReadUInt32BigEndian(frame[(offset + 4)..]);
            return (flags & 1) != 0 ? (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(frame[(offset + 8)..]), int.MaxValue) : 0;
        }

        if (frame.Length >= 36 + 18 && frame.Slice(36, 4).SequenceEqual("VBRI"u8))
            return (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(frame[(36 + 14)..]), int.MaxValue);

        return null;
    }
}
