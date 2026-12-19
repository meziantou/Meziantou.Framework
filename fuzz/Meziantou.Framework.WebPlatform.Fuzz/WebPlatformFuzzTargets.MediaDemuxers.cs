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
        foreach (var seed in GetSeeds("media-demuxer"))
        {
            yield return seed;
        }

        foreach (var seed in GetMediaContainerSeeds())
        {
            yield return seed;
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
