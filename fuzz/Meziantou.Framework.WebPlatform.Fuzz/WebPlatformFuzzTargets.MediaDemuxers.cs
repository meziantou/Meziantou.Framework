using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;
using Meziantou.Framework.WebPlatform.WebCodecs;
using AudioDecoder = Meziantou.Framework.WebPlatform.WebAudio.Decoding.AudioDecoder;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The demuxers of the media resources decoded by DecodingMediaBackend and decodeAudioData (MP4, WebM and Matroska, Ogg, MP3,
// ADTS, FLAC, WAV), and the playback of their packets with decoders that do not decode
public static partial class WebPlatformFuzzTargets
{
    /// <summary>The tokens of the media containers, and the boxes and the elements of the codec configurations.</summary>
    private static byte[][] MediaDemuxerTokens =>
    [
        .. MediaContainerTokens,
        .. FuzzDictionary.Binary([
            "hvc1", "hev1", "hvcC", "vpcC", "av1C", "esds", "dOps", "dfLa", "fLaC", ".mp3", "sowt", "ulaw", "alaw", "OpusTags", "\u0003vorbis", "\u0005vorbis",
            FuzzDictionary.Bytes([0x63, 0xA2]), FuzzDictionary.Bytes([0x86]), FuzzDictionary.Bytes([0xA3]), FuzzDictionary.Bytes([0xA1]), FuzzDictionary.Bytes([0x9F]),
            FuzzDictionary.Bytes([0xB5]), FuzzDictionary.Bytes([0x1C, 0x53, 0xBB, 0x6B]), FuzzDictionary.Bytes([0x2A, 0xD7, 0xB1]), FuzzDictionary.Bytes([0xFF, 0xF8]),
        ]),
    ];

    /// <summary>
    /// Demuxes a media file: the packets belong to a track with a codec, their sizes and their number are bounded, the packets
    /// read after a seek start with a key packet, and a resource received in two parts gives the packets of the whole file.
    /// </summary>
    [FuzzTarget("webplatform-media-demuxer", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetMediaDemuxerSeeds))]
    [FuzzDictionary(nameof(MediaDemuxerTokens))]
    public static void MediaDemuxerTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var demuxer = MediaDemuxer.Create(bytes, isComplete: true);
        if (demuxer is null)
            return;

        FuzzAssert.True(demuxer.Tracks.Count <= MediaDemuxer.MaxTracks, "The demuxer has too many tracks");
        var packets = ReadAllPackets(demuxer);
        FuzzAssert.True(packets.Count <= MediaDemuxer.MaxPackets, "The demuxer has too many packets");
        if (demuxer.Container is "webm")
        {
            FuzzAssert.True(packets.Count <= bytes.Length, $"{packets.Count} packets are read from {bytes.Length} bytes");
        }

        foreach (var packet in packets)
        {
            FuzzAssert.True(demuxer.Tracks.Any(track => track.Id == packet.TrackId && track.Codec.Length > 0), $"The packet of the track {packet.TrackId} has no track with a codec");
            FuzzAssert.True(packet.Duration >= 0, $"The packet has a negative duration {packet.Duration}");
        }

        if (packets.Count == 0)
            return;

        // Seeking restarts at a key packet, and seeking to the first packet reads every packet again
        var middle = packets[packets.Count / 2].Timestamp;
        FuzzAssert.True(demuxer.Seek(middle), "A complete resource cannot be seeked");
        if (demuxer.TryReadPacket(out var first) is MediaDemuxerReadStatus.Packet && packets.Exists(packet => packet.TrackId == first.TrackId && packet.IsKey))
        {
            FuzzAssert.True(first.IsKey, "The first packet after a seek is not a key packet");
        }

        // A resource received in two parts gives the same packets
        var progressive = MediaDemuxer.Create(bytes.AsMemory(0, bytes.Length / 2), isComplete: false);
        if (progressive is not null && progressive.Container == demuxer.Container)
        {
            var received = new List<MediaDemuxedPacket>();
            while (progressive.TryReadPacket(out var packet) is MediaDemuxerReadStatus.Packet)
            {
                received.Add(packet);
            }

            progressive.Update(bytes, isComplete: true);
            received.AddRange(ReadAllPackets(progressive));
            if (progressive.Error is null && demuxer.Error is null)
            {
                FuzzAssert.True(
                    received.Select(packet => (packet.TrackId, packet.Timestamp, packet.Data.Length)).SequenceEqual(packets.Select(packet => (packet.TrackId, packet.Timestamp, packet.Data.Length))),
                    "A resource received in two parts does not give the packets of the whole resource");
            }
        }
    }

    /// <summary>
    /// Demuxes a media file received in chunks of a size given by the first bytes: the number of packets indexed follows the
    /// content received, the end of the packets received is the one of a demuxer that reads the same bytes at once, and each
    /// track has the packets of the whole file.
    /// </summary>
    [FuzzTarget("webplatform-media-demuxer-chunks", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetMediaDemuxerChunksSeeds))]
    [FuzzDictionary(nameof(MediaDemuxerTokens))]
    public static void MediaDemuxerChunksTarget(ushort chunkSize, ReadOnlySpan<byte> data)
    {
        // The number of chunks is limited so that the comparisons take a short time
        var bytes = data.ToArray();
        var step = Math.Max(chunkSize % 4096 + 1, bytes.Length / 64);
        var packets = new List<MediaDemuxedPacket>();
        MediaDemuxer? demuxer = null;
        for (var length = Math.Min(step, bytes.Length); ; length = Math.Min(length + step, bytes.Length))
        {
            var isComplete = length == bytes.Length;
            var received = bytes.AsMemory(0, length);
            var whole = MediaDemuxer.Create(received, isComplete);
            if (demuxer is null)
            {
                demuxer = MediaDemuxer.Create(received, isComplete);
            }
            else
            {
                demuxer.Update(received, isComplete);
            }

            if (demuxer is not null)
            {
                packets.AddRange(ReadAllPackets(demuxer));

                // An entry of the tables describes one packet, except the samples of the same size: 4096 or 2 per byte for each track
                FuzzAssert.True(demuxer.IndexedPacketCount <= MediaDemuxer.MaxTracks * (4096L + (2 * length)), $"{demuxer.IndexedPacketCount} packets are indexed from {length} bytes");
                if (whole is not null && whole.Container == demuxer.Container && whole.Error is null && demuxer.Error is null && !isComplete)
                {
                    foreach (var track in demuxer.Tracks)
                    {
                        FuzzAssert.Equal(whole.GetAvailableEnd(track.Id), demuxer.GetAvailableEnd(track.Id), $"The end of the packets of the track {track.Id} depends on the chunks");
                    }
                }
            }

            if (!isComplete)
                continue;

            if (demuxer is { Error: null } && whole is { Error: null } && whole.Container == demuxer.Container)
            {
                FuzzAssert.True(Describe(packets).SequenceEqual(Describe(ReadAllPackets(whole))), "A resource received in chunks does not give the packets of the whole resource");
            }

            break;
        }

        // The packets of a track, whatever their order in the file
        static IEnumerable<(long TrackId, long Timestamp, long Duration, bool IsKey, int Length)> Describe(List<MediaDemuxedPacket> packets)
            => packets.Select(packet => (packet.TrackId, packet.Timestamp, packet.Duration, packet.IsKey, packet.Data.Length)).Order();
    }

    private static List<MediaDemuxedPacket> ReadAllPackets(MediaDemuxer demuxer)
    {
        var packets = new List<MediaDemuxedPacket>();
        while (demuxer.TryReadPacket(out var packet) is MediaDemuxerReadStatus.Packet)
        {
            packets.Add(packet);
        }

        return packets;
    }

    /// <summary>
    /// Plays a media file with <see cref="DecodingMediaBackend"/> and decoders that give a frame or a block of samples per
    /// packet: the player gives a frame at any position, the audio has the size asked, nothing fails; and
    /// <c>decodeAudioData()</c> decodes the file or rejects it as invalid.
    /// </summary>
    [FuzzTarget("webplatform-media-decoding", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetMediaDemuxerSeeds))]
    [FuzzDictionary(nameof(MediaDemuxerTokens))]
    public static void MediaDecodingTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var backend = new DecodingMediaBackend(new FuzzCodecs());
        var resource = new MediaResource("https://example.com/", contentType: null, bytes, isComplete: true, isVideoElement: true, TimeProvider.System);
        var match = backend.Match(resource);
        FuzzAssert.True(match is not MediaResourceMatch.NeedMoreData, "A complete resource needs more data");
        using (var player = backend.CreatePlayer(resource))
        {
            FuzzAssert.Equal(match is MediaResourceMatch.Supported, player is not null, "Match does not agree with CreatePlayer");
            if (player is not null)
            {
                var duration = double.IsFinite(player.Duration) ? player.Duration : 10;
                foreach (var time in new[] { 0, duration / 2, duration / 4, duration })
                {
                    player.Seek(time);
                    if (player.ProvidesVideoFrames)
                    {
                        _ = player.GetVideoFrame();
                    }

                    if (player.AudioChannelCount > 0)
                    {
                        var samples = new float[player.AudioChannelCount * 64];
                        player.ReadAudio((long)(time * player.AudioSampleRate), samples);
                        FuzzAssert.True(Array.TrueForAll(samples, float.IsFinite), "The audio has a sample that is not a finite number");
                    }
                }

                // The decoders never fail: the player fails only on the data that the demuxer reports as invalid
                if (player.Error is not MediaPlayerError.None)
                {
                    FuzzAssert.Equal(MediaPlayerError.Decode, player.Error, "The player failed: " + player.ErrorMessage);
                    FuzzAssert.True(HasDemuxerError(bytes), $"The player failed on data that the demuxer reads: {player.ErrorMessage}");
                }
                FuzzAssert.True(player.DroppedVideoFrames <= player.TotalVideoFrames, "More frames are dropped than displayed");
            }
        }

        // A codec that rejects the configuration of the tracks gives no player
        using (var player = new DecodingMediaBackend(new RejectingCodecs()).CreatePlayer(resource))
        {
            FuzzAssert.True(player is null, "The backend plays a file without decoder");
        }

        try
        {
            var decoded = AudioDecoder.Decode(bytes, 48000, new FuzzCodecs());
            FuzzAssert.True(decoded.Channels.Length > 0 && decoded.Channels.All(channel => channel.Length == decoded.Channels[0].Length), "The channels have different lengths");
        }
        catch (InvalidDataException)
        {
        }
    }

    private static bool HasDemuxerError(byte[] bytes)
    {
        if (MediaDemuxer.Create(bytes, isComplete: true) is not { } demuxer)
            return false;

        while (demuxer.TryReadPacket(out _) is MediaDemuxerReadStatus.Packet)
        {
        }

        return demuxer.Error is not null;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMediaDemuxerSeeds()
    {
        yield return ("mp4-constant-sample-size", CreatePcmMp4(sampleCount: 6000, sampleSize: 2, new byte[12000]));
        yield return ("mp4-constant-sample-size-truncated", CreatePcmMp4(sampleCount: 4_190_000, sampleSize: 1, new byte[100]));
        yield return ("webm-laces", CreateWebM([0x80, 0xFC], [0x82, 1, 1, 0xFC, 0xFD], [0x84, 1, 0xFC, 0xFD], [0x86, 1, 0x81, 0xFC, 0xFD]));
        yield return ("webm-empty-laces", CreateWebM([0x84, 0xFF], [0x82, 1, 0, 0xFC]));
        foreach (var seed in GetSeeds("media-demuxer"))
        {
            yield return seed;
        }

        foreach (var seed in GetMediaContainerSeeds())
        {
            yield return seed;
        }
    }

    // Each file in chunks of 1 byte (at least 1/64 of the file) and of 1000 bytes
    private static IEnumerable<(string Name, byte[] Data)> GetMediaDemuxerChunksSeeds()
    {
        foreach (var (name, data) in GetMediaDemuxerSeeds())
        {
            yield return (name + "-small-chunks", [0, 0, .. data]);
            yield return (name + "-large-chunks", [0xE7, 0x03, .. data]);
        }
    }

    /// <summary>A WebM file whose audio track has a simple block per element of <paramref name="blocks"/> (the flags of the block, then its content).</summary>
    private static byte[] CreateWebM(params ReadOnlySpan<byte[]> blocks)
    {
        var cluster = new List<byte>(Element([0xE7], [0]));
        foreach (var block in blocks)
        {
            cluster.AddRange(Element([0xA3], [0x81, 0, 0, .. block]));
        }

        return
        [
            .. Element([0x1A, 0x45, 0xDF, 0xA3], Element([0x42, 0x82], "webm"u8)),
            .. Element([0x18, 0x53, 0x80, 0x67],
            [
                .. Element([0x16, 0x54, 0xAE, 0x6B], Element([0xAE],
                [
                    .. Element([0xD7], [1]),
                    .. Element([0x73, 0xC5], [1]),
                    .. Element([0x83], [2]),
                    .. Element([0x86], "A_OPUS"u8),
                    .. Element([0xE1], [.. Element([0x9F], [1]), .. Element([0xB5], [0x47, 0x3B, 0x80, 0])]),
                ])),
                .. Element([0x1F, 0x43, 0xB6, 0x75], [.. cluster]),
            ]),
        ];

        // The size is written on 4 bytes
        static byte[] Element(ReadOnlySpan<byte> id, ReadOnlySpan<byte> content) => [.. id, (byte)(0x10 | (content.Length >> 24)), (byte)(content.Length >> 16), (byte)(content.Length >> 8), (byte)content.Length, .. content];
    }

    /// <summary>An MP4 file of PCM audio whose samples have the same size: a movie box, then the bytes of the samples.</summary>
    private static byte[] CreatePcmMp4(uint sampleCount, uint sampleSize, byte[] samples)
    {
        var header = Create(chunkOffset: 0);
        return [.. Create((uint)header.Length), .. samples];

        byte[] Create(uint chunkOffset) =>
        [
            .. Box("ftyp", [.. "isom"u8, 0, 0, 2, 0]),
            .. Box("moov",
            [
                .. Box("mvhd", [.. new byte[12], .. UInt32(1000), .. new byte[80]]),
                .. Box("trak",
                [
                    .. Box("tkhd", [.. new byte[12], .. UInt32(1), .. new byte[68]]),
                    .. Box("mdia",
                    [
                        .. Box("mdhd", [.. new byte[12], .. UInt32(8000), .. UInt32(sampleCount), .. new byte[4]]),
                        .. Box("hdlr", [.. new byte[8], .. "soun"u8, .. new byte[13]]),
                        .. Box("minf", Box("stbl",
                        [
                            .. Box("stsd", [.. UInt32(0), .. UInt32(1), .. Box("sowt", [.. new byte[16], 0, 1, 0, 16, .. new byte[4], .. UInt32(8000 << 16)])]),
                            .. Box("stts", [.. UInt32(0), .. UInt32(1), .. UInt32(sampleCount), .. UInt32(1)]),
                            .. Box("stsc", [.. UInt32(0), .. UInt32(1), .. UInt32(1), .. UInt32(sampleCount), .. UInt32(1)]),
                            .. Box("stsz", [.. UInt32(0), .. UInt32(sampleSize), .. UInt32(sampleCount)]),
                            .. Box("stco", [.. UInt32(0), .. UInt32(1), .. UInt32(chunkOffset)]),
                        ])),
                    ]),
                ]),
            ]),
            .. UInt32((uint)samples.Length + 8), .. "mdat"u8,
        ];

        static byte[] Box(string type, ReadOnlySpan<byte> content) => [.. UInt32((uint)content.Length + 8), .. System.Text.Encoding.ASCII.GetBytes(type), .. content];

        static byte[] UInt32(uint value)
        {
            var bytes = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return bytes;
        }
    }

    /// <summary>The codecs of the fuzz targets: every codec is supported, a video packet gives a 2x2 frame and an audio packet gives 1024 frames of silence.</summary>
    private sealed class FuzzCodecs : MediaCodecBackend
    {
        public override bool IsConfigSupported(AudioDecoderConfig config) => true;

        public override bool IsConfigSupported(VideoDecoderConfig config) => true;

        public override MediaAudioDecoder? CreateAudioDecoder(AudioDecoderConfig config) => new FuzzAudioDecoder((int)config.NumberOfChannels);

        public override MediaVideoDecoder? CreateVideoDecoder(VideoDecoderConfig config) => new FuzzVideoDecoder();
    }

    private sealed class RejectingCodecs : MediaCodecBackend
    {
        public override bool IsConfigSupported(AudioDecoderConfig config) => true;

        public override bool IsConfigSupported(VideoDecoderConfig config) => true;

        public override MediaAudioDecoder? CreateAudioDecoder(AudioDecoderConfig config) => throw new InvalidDataException("The description is invalid.");

        public override MediaVideoDecoder? CreateVideoDecoder(VideoDecoderConfig config) => throw new InvalidDataException("The description is invalid.");
    }

    private sealed class FuzzVideoDecoder : MediaVideoDecoder
    {
        public override IReadOnlyList<VideoFrame> Decode(EncodedVideoChunk chunk)
            => [new VideoFrame(new byte[16], new VideoFrameBufferInit { Format = VideoPixelFormat.RGBA, CodedWidth = 2, CodedHeight = 2, Timestamp = chunk.Timestamp })];
    }

    private sealed class FuzzAudioDecoder(int channels) : MediaAudioDecoder
    {
        public override IReadOnlyList<AudioData> Decode(EncodedAudioChunk chunk)
        {
            var count = Math.Clamp(channels, 1, 8);
            return [new AudioData(new AudioDataInit
            {
                Format = AudioSampleFormat.F32,
                SampleRate = 48000,
                NumberOfChannels = (uint)count,
                NumberOfFrames = 1024,
                Timestamp = chunk.Timestamp,
                Data = new byte[1024 * count * sizeof(float)],
            })];
        }
    }
}
