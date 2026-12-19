using System.Buffers.Binary;

namespace Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;

/// <summary>
/// The demuxer of the Ogg files (RFC 3533) of Opus (RFC 7845) and Vorbis. The timestamps count the samples of the packets
/// from the start of the stream: the table of contents of the Opus packets, the modes of the Vorbis setup header.
/// </summary>
internal sealed class OggDemuxer : MediaDemuxer
{
    private const int MaxPacketSize = 16 * 1024 * 1024;

    private readonly Dictionary<uint, StreamState> _streams = [];
    private long _position;

    public override string Container => "ogg";

    protected override void Parse()
    {
        var data = Content.Span;
        while (_position + 27 <= data.Length)
        {
            var page = data[(int)_position..];
            if (!page[..4].SequenceEqual("OggS"u8) || page[4] != 0)
                throw new InvalidDataException("A page is invalid");

            var headerType = page[5];
            var serial = BinaryPrimitives.ReadUInt32LittleEndian(page[14..]);
            var segmentCount = page[26];
            if (27 + segmentCount > page.Length)
                break;

            var bodyLength = 0;
            for (var i = 0; i < segmentCount; i++)
            {
                bodyLength += page[27 + i];
            }

            var pageLength = 27 + segmentCount + bodyLength;
            if (pageLength > page.Length)
                break;

            if (!_streams.TryGetValue(serial, out var stream))
            {
                if ((headerType & 2) == 0 || HasTracks)
                {
                    // A page of an unknown stream that does not start it (a chained file): ignored
                    _position += pageLength;
                    continue;
                }

                if (_streams.Count >= MaxTracks)
                    throw new InvalidDataException("The file has too many streams");

                stream = new StreamState(serial);
                _streams[serial] = stream;
            }
            else if ((headerType & 2) == 0 && !HasTracks && _streams.Values.All(state => state.IsConfigured))
            {
                HasTracks = true;
            }

            var bodyOffset = (int)_position + 27 + segmentCount;
            var segmentStart = bodyOffset;
            if ((headerType & 1) == 0)
            {
                stream.PendingPacket.Clear();
            }

            for (var i = 0; i < segmentCount; i++)
            {
                var segmentLength = page[27 + i];
                if (stream.PendingPacket.Count + segmentLength > MaxPacketSize)
                    throw new InvalidDataException("A packet is too large");

                stream.PendingPacket.AddRange(data.Slice(segmentStart, segmentLength));
                segmentStart += segmentLength;
                if (segmentLength < 255)
                {
                    OnPacket(stream, [.. stream.PendingPacket]);
                    stream.PendingPacket.Clear();
                }
            }

            _position += pageLength;
        }

        if (IsContentComplete && _position + 27 > data.Length)
        {
            HasTracks |= Tracks.Count > 0;
            IsIndexComplete = true;
        }
    }

    private void OnPacket(StreamState stream, byte[] packet)
    {
        if (!stream.IsConfigured)
        {
            ReadHeader(stream, packet);
            return;
        }

        if (stream.Codec.Length == 0 || packet.Length == 0)
            return;

        long duration;
        if (stream.Codec == "opus")
        {
            duration = CodecConfigurations.OpusPacketSamples(packet);
        }
        else
        {
            // Vorbis: an audio packet starts with a 0 bit, then its mode
            if ((packet[0] & 1) != 0 || stream.ModeBlockFlags is null)
                return;

            var mode = (packet[0] & stream.ModeMask) >> 1;
            var blockSize = mode < stream.ModeBlockFlags.Length && stream.ModeBlockFlags[mode] ? stream.BlockSize1 : stream.BlockSize0;
            if (stream.PreviousBlockSize == 0)
            {
                // The first audio packet only primes the overlap of the decoder, which outputs no sample for it: the
                // samples of the next packet start the stream, so the first one ends at 0 (as FFmpeg 9 times it)
                duration = blockSize / 2;
                stream.Samples -= duration;
            }
            else
            {
                duration = (stream.PreviousBlockSize + blockSize) / 4;
            }

            stream.PreviousBlockSize = blockSize;
        }

        var timestamp = ToMicroseconds(stream.Samples - stream.PreSkip, stream.SampleRate);
        var end = ToMicroseconds(stream.Samples + duration - stream.PreSkip, stream.SampleRate);
        stream.Samples += duration;
        AddPacket(stream.Serial, packet, timestamp, end - timestamp, isKey: true);
    }

    private void ReadHeader(StreamState stream, byte[] packet)
    {
        if (stream.Headers.Count == 0)
        {
            if (CodecConfigurations.ReadOpusHead(packet) is { } opus)
            {
                stream.Codec = "opus";
                stream.SampleRate = 48000;
                stream.Channels = opus.Channels;
                stream.PreSkip = opus.PreSkip;
                stream.Description = packet;
                stream.HeaderCount = 2;
            }
            else if (packet.Length >= 30 && packet[0] == 1 && packet.AsSpan(1, 6).SequenceEqual("vorbis"u8))
            {
                stream.Codec = "vorbis";
                stream.Channels = packet[11];
                stream.SampleRate = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(12)), int.MaxValue);
                stream.BlockSize0 = 1 << (packet[28] & 0xF);
                stream.BlockSize1 = 1 << (packet[28] >> 4);
                stream.HeaderCount = 3;
            }
            else
            {
                // Not supported (FLAC, Theora, Speex...): its packets are ignored
                stream.Codec = "";
                stream.HeaderCount = 1;
            }
        }

        stream.Headers.Add(packet);
        if (stream.Headers.Count < stream.HeaderCount)
            return;

        if (stream.Codec == "vorbis")
        {
            stream.Description = XiphLacing(stream.Headers);
            stream.ModeBlockFlags = ReadVorbisModes(stream.Headers[2], out var modeMask);
            stream.ModeMask = modeMask;
            if (stream.ModeBlockFlags is null || stream.SampleRate <= 0)
            {
                stream.Codec = "";
            }
        }

        stream.IsConfigured = true;
        AddTrack(new MediaDemuxedTrack(stream.Serial, IsVideo: false, stream.Codec, stream.Codec.Length == 0 ? null : stream.Description)
        {
            SampleRate = stream.SampleRate,
            ChannelCount = stream.Channels,
        });
    }

    /// <summary>The description of the Vorbis decoders: the three header packets with the Xiph lacing of their sizes.</summary>
    private static byte[] XiphLacing(List<byte[]> headers)
    {
        var result = new List<byte> { (byte)(headers.Count - 1) };
        for (var i = 0; i < headers.Count - 1; i++)
        {
            var length = headers[i].Length;
            while (length >= 255)
            {
                result.Add(255);
                length -= 255;
            }

            result.Add((byte)length);
        }

        foreach (var header in headers)
        {
            result.AddRange(header);
        }

        return [.. result];
    }

    /// <summary>
    /// Reads the block flags of the modes of a Vorbis setup header. The modes are at the end of the header, after the
    /// codebooks: the header is read backwards from its framing bit (the method of FFmpeg's Vorbis parser).
    /// </summary>
    private static bool[]? ReadVorbisModes(byte[] setup, out int modeMask)
    {
        modeMask = 0;
        if (setup.Length < 7 || setup[0] != 5)
            return null;

        var reader = new ReverseBitReader(setup);
        var framingBit = -1;
        while (reader.Remaining > 97)
        {
            if (reader.ReadBit())
            {
                framingBit = reader.Position;
                break;
            }
        }

        if (framingBit < 0)
            return null;

        int modeCount = 0, lastModeCount = 0;
        while (reader.Remaining >= 97)
        {
            if (reader.ReadBits(8) > 63 || reader.ReadBits(16) != 0 || reader.ReadBits(16) != 0)
                break;

            reader.ReadBit();
            modeCount++;
            if (modeCount > 64)
                break;

            if (reader.PeekBits(6) + 1 == modeCount)
            {
                lastModeCount = modeCount;
            }
        }

        if (lastModeCount == 0)
            return null;

        reader = new ReverseBitReader(setup);
        reader.Skip(framingBit);
        var result = new bool[lastModeCount];
        for (var i = lastModeCount - 1; i >= 0; i--)
        {
            reader.Skip(40);
            result[i] = reader.ReadBit();
        }

        modeMask = ((1 << (System.Numerics.BitOperations.Log2((uint)Math.Max(lastModeCount - 1, 1)) + 1)) - 1) << 1;
        if (lastModeCount == 1)
        {
            modeMask = 0;
        }

        return result;
    }

    private static long ToMicroseconds(long samples, int sampleRate) => (long)Math.Round(samples * 1_000_000.0 / sampleRate, MidpointRounding.AwayFromZero);

    /// <summary>Reads the bits of a buffer from its end: the bits of a Vorbis packet are packed from the least significant one.</summary>
    private struct ReverseBitReader(byte[] data)
    {
        public int Position { get; private set; }

        public readonly int Remaining => (data.Length * 8) - Position;

        public bool ReadBit() => ReadBits(1) != 0;

        public uint ReadBits(int count)
        {
            var result = PeekBits(count);
            Position += count;
            return result;
        }

        public readonly uint PeekBits(int count)
        {
            uint result = 0;
            for (var i = 0; i < count; i++)
            {
                var bitIndex = Position + i;
                var byteIndex = bitIndex >> 3;
                var bit = byteIndex < data.Length ? (data[data.Length - 1 - byteIndex] >> (7 - (bitIndex & 7))) & 1 : 0;
                result = (result << 1) | (uint)bit;
            }

            return result;
        }

        public void Skip(int count) => Position += count;
    }

    private sealed class StreamState(uint serial)
    {
        public uint Serial { get; } = serial;

        public List<byte> PendingPacket { get; } = [];

        public List<byte[]> Headers { get; } = [];

        public int HeaderCount { get; set; }

        public bool IsConfigured { get; set; }

        public string Codec { get; set; } = "";

        public byte[]? Description { get; set; }

        public int SampleRate { get; set; }

        public int Channels { get; set; }

        public int PreSkip { get; set; }

        public long Samples { get; set; }

        public int BlockSize0 { get; set; }

        public int BlockSize1 { get; set; }

        public int PreviousBlockSize { get; set; }

        public bool[]? ModeBlockFlags { get; set; }

        public int ModeMask { get; set; }
    }
}
