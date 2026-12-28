using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebCodecs;
using Microsoft.Extensions.Time.Testing;
using AudioDecoder = Meziantou.Framework.WebPlatform.WebAudio.Decoding.AudioDecoder;

namespace Meziantou.Framework.WebPlatform.Tests.MediaContainers;

/// <summary>
/// <see cref="DecodingMediaBackend"/> with a codec backend whose decoders give a frame or a block of samples per packet,
/// whose values are the timestamp of the packet: the tests check which packets are decoded for a time of the media timeline.
/// </summary>
public sealed class DecodingMediaBackendTests
{
    private readonly FakeTimeProvider _clock = new();

    private MediaResource CreateResource(string name, bool isVideoElement = true, int? length = null)
    {
        var content = File.ReadAllBytes(MediaDemuxerTests.FixturePath(name));
        return new MediaResource("https://example.com/" + name, contentType: null, content.AsMemory(0, length ?? content.Length), isComplete: length is null, isVideoElement, _clock);
    }

    [Fact]
    public void CanPlayType_ChecksTheCodecsOfTheCodecBackend()
    {
        var backend = new DecodingMediaBackend(new FakeCodecs("vp09", "opus"));
        Assert.Equal(MediaTypeSupport.Probably, backend.CanPlayType("video/webm", ["vp9", "opus"]));
        Assert.Equal(MediaTypeSupport.Probably, backend.CanPlayType("video/webm", ["vp09.00.10.08"]));
        Assert.Equal(MediaTypeSupport.Maybe, backend.CanPlayType("video/webm", []));
        Assert.Equal(MediaTypeSupport.NotSupported, backend.CanPlayType("video/webm", ["vp8"]));
        Assert.Equal(MediaTypeSupport.NotSupported, backend.CanPlayType("video/mp4", ["avc1.64000a"]));
        Assert.Equal(MediaTypeSupport.NotSupported, backend.CanPlayType("video/quicktime", []));
    }

    [Fact]
    public void Player_DecodesTheFrameOfTheCurrentPosition()
    {
        var codecs = new FakeCodecs("vp09");
        var backend = new DecodingMediaBackend(codecs);
        var resource = CreateResource("vp9.webm");
        Assert.Equal(MediaResourceMatch.Supported, backend.Match(resource));

        using var player = backend.CreatePlayer(resource);
        Assert.NotNull(player);
        Assert.True(player.ProvidesVideoFrames);
        Assert.Equal((64, 64), (player.VideoWidth, player.VideoHeight));

        // The frames are at 40ms intervals: the red channel is the index of the frame
        Assert.Equal(0, GetFrameIndex(player));
        Assert.Same(player.GetVideoFrame(), player.GetVideoFrame());

        player.Play();
        _clock.Advance(TimeSpan.FromMilliseconds(130));
        Assert.Equal(3, GetFrameIndex(player));

        // The frames that were not painted are dropped
        Assert.Equal(4, player.TotalVideoFrames);
        Assert.Equal(2, player.DroppedVideoFrames);

        // A seek backwards restarts at the key frame
        var resets = codecs.VideoDecoders[0].ResetCount;
        player.Seek(0.05);
        Assert.Equal(1, GetFrameIndex(player));
        Assert.Equal(resets + 1, codecs.VideoDecoders[0].ResetCount);

        player.Seek(10);
        Assert.Equal(9, GetFrameIndex(player));
    }

    [Fact]
    public void Player_ClosesTheFramesBeforeTheOneToDisplayWhileItDecodes()
    {
        const int FrameCount = 300;
        var writer = new WebMWriter([new WebMTrack(1, IsVideo: true, "V_VP8", Width: 64, Height: 48)]);
        for (var i = 0; i < FrameCount; i++)
        {
            writer.WriteFrame(1, i * 40, isKeyFrame: i == 0, [0x10, 0, 0, 0x9D, 0x01, 0x2A, 64, 0, 48, 0, 0, 0, 0, 0]);
        }

        var codecs = new FakeCodecs("vp8");
        var backend = new DecodingMediaBackend(codecs);
        using var player = backend.CreatePlayer(new MediaResource("https://example.com/video.webm", contentType: null, writer.TakeBytes(), isComplete: true, isVideoElement: true, _clock));
        Assert.NotNull(player);

        // The frames of the group of pictures up to the position are decoded, but only the last one is displayed
        player.Seek(11);
        Assert.Equal(275 % 256, GetFrameIndex(player));
        var decoder = Assert.Single(codecs.VideoDecoders);
        Assert.InRange(decoder.DecodedFrames.Count, 276, 280);
        Assert.InRange(decoder.MaxOpenFrames, 1, 3);
        Assert.Equal(1, player.TotalVideoFrames);
        Assert.Equal(0, player.DroppedVideoFrames);
    }

    /// <summary>Gets the index of the frame that the player shows.</summary>
    /// <remarks>
    /// <see cref="FakeVideoDecoder"/> writes the index of the frame in the red channel of every pixel, and the frames of
    /// the player are RGBA: the first byte is the red channel of the first pixel.
    /// </remarks>
    private static int GetFrameIndex(MediaPlayer player)
    {
        var frame = player.GetVideoFrame();
        Assert.NotNull(frame);
        return frame.Pixels.Span[0];
    }

    [Fact]
    public void Player_DecodesTheAudioOfAPosition()
    {
        var backend = new DecodingMediaBackend(new FakeCodecs("opus"));
        using var player = backend.CreatePlayer(CreateResource("opus.ogg", isVideoElement: false));
        Assert.NotNull(player);
        Assert.False(player.ProvidesVideoFrames);
        Assert.Equal((48000, 2), (player.AudioSampleRate, player.AudioChannelCount));

        // The samples are the timestamp of their packet, in milliseconds: the packets of an Opus stream last 20ms
        foreach (var time in new[] { 0.1, 0.35, 0.02, 0.45 })
        {
            var samples = new float[2 * 4];
            player.ReadAudio((long)(time * 48000), samples);
            var expected = (Math.Floor((time * 1000 + 6.5) / 20) * 20) - 6.5;
            Assert.Equal(expected, (double)samples[0], 0.01);
            Assert.Equal(expected, (double)samples[^1], 0.01);
        }

        // The frames after the end are silent
        var silence = new float[4];
        player.ReadAudio(48000 * 5, silence);
        Assert.Equal([0f, 0f, 0f, 0f], silence);
    }

    [Fact]
    public void Match_ResourceWithoutDecodableTrackIsNotSupported()
    {
        var backend = new DecodingMediaBackend(new FakeCodecs("opus"));
        var resource = CreateResource("vp9.webm");
        Assert.Equal(MediaResourceMatch.NotSupported, backend.Match(resource));
        Assert.Null(backend.CreatePlayer(resource));

        // The metadata backend plays it once combined
        using var player = MediaBackend.Combine(backend, MetadataMediaBackend.Instance).CreatePlayer(resource);
        Assert.NotNull(player);
        Assert.False(player.ProvidesVideoFrames);
    }

    [Fact]
    public void Match_IncompleteResourceNeedsMoreData()
    {
        var backend = new DecodingMediaBackend(new FakeCodecs("vp09"));
        Assert.Equal(MediaResourceMatch.NeedMoreData, backend.Match(CreateResource("vp9.webm", length: 20)));
    }

    [Fact]
    public void Player_IncompleteResourcePlaysTheReceivedPackets()
    {
        var content = File.ReadAllBytes(MediaDemuxerTests.FixturePath("vp9.webm"));
        var backend = new DecodingMediaBackend(new FakeCodecs("vp09"));
        var resource = new MediaResource("https://example.com/vp9.webm", contentType: null, content.AsMemory(0, content.Length - 60), isComplete: false, isVideoElement: true, _clock);
        Assert.Equal(MediaResourceMatch.Supported, backend.Match(resource));
        using var player = backend.CreatePlayer(resource);
        Assert.NotNull(player);

        // The frames received can be played: the position stops at their end while the last ones download
        Assert.Equal(MediaReadyState.HaveFutureData, player.ReadyState);
        var buffered = Assert.Single(player.Buffered);
        Assert.InRange(buffered.End, 0.1, 0.39);
        Assert.Equal(0, GetFrameIndex(player));
        player.Play();
        _clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(buffered.End, player.CurrentTime);
        Assert.Equal(MediaReadyState.HaveMetadata, player.ReadyState);

        player.OnDataReceived(content, isComplete: true);
        Assert.Equal(MediaReadyState.HaveEnoughData, player.ReadyState);
    }

    [Fact]
    public void Player_InvalidDataAfterValidPacketsIsADecodeError()
    {
        // A page of an unknown version follows the pages of the Ogg file
        byte[] content = [.. File.ReadAllBytes(MediaDemuxerTests.FixturePath("opus.ogg")), .. "OggS"u8, 1, .. new byte[22]];
        var backend = new DecodingMediaBackend(new FakeCodecs("opus"));
        using var player = backend.CreatePlayer(new MediaResource("https://example.com/opus.ogg", contentType: null, content, isComplete: true, isVideoElement: false, _clock));
        Assert.NotNull(player);

        var samples = new float[2 * 48000];
        player.ReadAudio(0, samples);
        Assert.Equal(MediaPlayerError.Decode, player.Error);
        Assert.Throws<InvalidDataException>(() => AudioDecoder.Decode(content, 48000, new FakeCodecs("opus")));
    }

    [Fact]
    public void Player_DecoderFailureIsADecodeError()
    {
        var backend = new DecodingMediaBackend(new FakeCodecs("vp09") { Fail = true });
        using var player = backend.CreatePlayer(CreateResource("vp9.webm"));
        Assert.NotNull(player);
        Assert.Null(player.GetVideoFrame());
        Assert.Equal(MediaPlayerError.Decode, player.Error);
        Assert.Contains("broken", player.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void CreatePlayer_CodecThatRejectsTheConfigurationGivesNoPlayer()
    {
        var backend = new DecodingMediaBackend(new FakeCodecs("vp09") { RejectConfiguration = true });
        Assert.Null(backend.CreatePlayer(CreateResource("vp9.webm")));

        // The element has an error: nothing is thrown out of the event loop
        using var contexts = new BrowsingContextScope();
        var context = contexts.Create(new WebPlatform.Dom.BrowsingContextOptions { MediaBackend = backend, TimeProvider = _clock });
        var document = context.Navigate("https://example.com/", _ => "<video></video>");
        var video = Assert.IsType<HtmlVideoElement>(document.QuerySelector("video"));
        video.SrcObject = new WebPlatform.Dom.FileApi.Blob([File.ReadAllBytes(MediaDemuxerTests.FixturePath("vp9.webm"))]);
        contexts.EventLoop.RunUntilIdle();
        Assert.Equal(MediaError.MediaErrSrcNotSupported, video.Error?.Code);
    }

    [Fact]
    public void DecodeAudioData_DecodesWithTheCodecBackend()
    {
        var data = File.ReadAllBytes(MediaDemuxerTests.FixturePath("opus.ogg"));
        Assert.Throws<InvalidDataException>(() => AudioDecoder.Decode(data, 48000, codecs: null));
        Assert.Throws<InvalidDataException>(() => AudioDecoder.Decode(data, 48000, new FakeCodecs("mp3")));

        var decoded = AudioDecoder.Decode(data, 48000, new FakeCodecs("opus"));
        Assert.Equal(2, decoded.Channels.Length);
        Assert.Equal(48000f, decoded.SampleRate);

        // The pre-skip (the frames before the time 0) is dropped
        Assert.Equal(-6.5f, decoded.Channels[0][0]);
        Assert.Equal(13.5f, decoded.Channels[0][960 - 312]);
        Assert.Equal(-6.5 + (20 * 25), (double)decoded.Channels[1][^1], 0.01);
        Assert.Equal(26 * 960 - 312, decoded.Channels[0].Length);
    }

    [Fact]
    public void AudioDecoders_HaveTheMaximumSizeOfTheDecodedAudio()
    {
        var codecs = new FakeCodecs("opus");
        var content = File.ReadAllBytes(MediaDemuxerTests.FixturePath("opus.ogg"));
        var resource = new MediaResource("https://example.com/opus.ogg", contentType: null, content, isComplete: true, isVideoElement: false, _clock) { MaxDecodedAudioSize = 1234 };
        using var player = new DecodingMediaBackend(codecs).CreatePlayer(resource);
        Assert.NotNull(player);
        Assert.Equal(1234, Assert.Single(codecs.AudioDecoders).MaxDecodedSize);

        AudioDecoder.GetResult(AudioDecoder.DecodeInSteps(content, 48000, codecs, maxDecodedSize: 10_000_000, codecOwner: null));
        Assert.Equal(10_000_000, codecs.AudioDecoders[^1].MaxDecodedSize);
    }

    private sealed class FakeCodecs(params string[] codecs) : MediaCodecBackend
    {
        public List<MediaAudioDecoder> AudioDecoders { get; } = [];

        public bool Fail { get; init; }

        /// <summary>Whether the creation of a video decoder throws, as for an invalid <c>avcC</c> box.</summary>
        public bool RejectConfiguration { get; init; }

        public List<FakeVideoDecoder> VideoDecoders { get; } = [];

        private bool IsSupported(string codec) => codecs.Any(prefix => codec.StartsWith(prefix, StringComparison.Ordinal));

        public override bool IsConfigSupported(AudioDecoderConfig config) => IsSupported(config.Codec);

        public override bool IsConfigSupported(VideoDecoderConfig config) => IsSupported(config.Codec);

        public override MediaAudioDecoder? CreateAudioDecoder(AudioDecoderConfig config)
        {
            if (!IsSupported(config.Codec))
                return null;

            var decoder = new FakeAudioDecoder();
            AudioDecoders.Add(decoder);
            return decoder;
        }

        public override MediaVideoDecoder? CreateVideoDecoder(VideoDecoderConfig config)
        {
            if (!IsSupported(config.Codec))
                return null;

            if (RejectConfiguration)
                throw new InvalidDataException("The description is truncated");

            var decoder = new FakeVideoDecoder(Fail);
            VideoDecoders.Add(decoder);
            return decoder;
        }
    }

    /// <summary>
    /// Gives a 2x2 RGBA frame per packet whose red channel is the index of the frame: the fixtures have 25 frames per
    /// second, so the index is the timestamp of the packet divided by 40 ms.
    /// </summary>
    private sealed class FakeVideoDecoder(bool fail) : MediaVideoDecoder
    {
        public int ResetCount { get; private set; }

        public List<VideoFrame> DecodedFrames { get; } = [];

        /// <summary>The largest number of frames that were not closed when a packet was decoded, the frame of the packet included.</summary>
        public int MaxOpenFrames { get; private set; }

        public override IReadOnlyList<VideoFrame> Decode(EncodedVideoChunk chunk)
        {
            if (fail)
                throw new InvalidOperationException("The decoder is broken");

            var pixels = new byte[2 * 2 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = (byte)(chunk.Timestamp / 40000);
                pixels[i + 3] = 255;
            }

            var frame = new VideoFrame(pixels, new VideoFrameBufferInit { Format = VideoPixelFormat.RGBA, CodedWidth = 2, CodedHeight = 2, Timestamp = chunk.Timestamp });
            DecodedFrames.Add(frame);
            MaxOpenFrames = Math.Max(MaxOpenFrames, DecodedFrames.Count(decoded => decoded.Format is not null));
            return [frame];
        }

        public override void Reset() => ResetCount++;
    }

    /// <summary>Gives 20ms of samples per packet at 48 kHz on two channels: the timestamp of the packet in milliseconds.</summary>
    private sealed class FakeAudioDecoder : MediaAudioDecoder
    {
        public override IReadOnlyList<AudioData> Decode(EncodedAudioChunk chunk)
        {
            var samples = new float[960 * 2];
            Array.Fill(samples, chunk.Timestamp / 1000f);
            return [new AudioData(new AudioDataInit
            {
                Format = AudioSampleFormat.F32,
                SampleRate = 48000,
                NumberOfChannels = 2,
                NumberOfFrames = 960,
                Timestamp = chunk.Timestamp,
                Data = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan())).ToArray(),
            })];
        }
    }
}
