using System.Buffers.Binary;
using System.Runtime.Versioning;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Tests;

public sealed class SystemMediaCodecBackendTests
{
    private static readonly long[] VideoTimestamps = [0, 40000, 80000, 120000, 160000, 200000, 240000, 280000, 320000, 360000];

    public static TheoryData<string> VideoFixtures => ["h264.mp4", "hevc.mp4", "vp8.webm", "vp9.webm", "av1.mp4"];

    public static TheoryData<string> AudioFixtures => ["aac.m4a", "mp3.mp3", "opus.ogg", "vorbis.ogg", "flac.flac"];

    [Fact]
    public void Create_ReturnsBackendOnSupportedOperatingSystems()
    {
        var backend = SystemMediaCodecBackend.Create();
        // Windows Server and the N editions of Windows have no Media Foundation unless its feature is installed
        if (OperatingSystem.IsMacOS() || (OperatingSystem.IsWindows() && File.Exists(Path.Combine(Environment.SystemDirectory, "mfplat.dll"))))
        {
            Assert.NotNull(backend);
        }
    }

    [Fact]
    public void Create_RejectsUnsupportedPixelFormats()
    {
        Assert.Throws<ArgumentException>(() => SystemMediaCodecBackend.Create(new SystemMediaCodecOptions { VideoPixelFormat = VideoPixelFormat.I420 }));
    }

    [Theory]
    [MemberData(nameof(VideoFixtures))]
    public void DecodeVideo_Nv12(string name)
    {
        var fixture = MediaFixture.Load(name);
        var backend = CreateBackend(new SystemMediaCodecOptions { PreferSoftwareDecoding = true });
        var config = fixture.CreateVideoConfig();
        Assert.SkipUnless(backend.IsConfigSupported(config), $"The codec '{fixture.Codec}' is not supported by this machine");

        var frames = DecodeAll(backend, config, fixture.VideoChunks());
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [MemberData(nameof(VideoFixtures))]
    public void DecodeVideo_Bgra(string name)
    {
        var fixture = MediaFixture.Load(name);
        var backend = CreateBackend(new SystemMediaCodecOptions { VideoPixelFormat = VideoPixelFormat.BGRA });
        var config = fixture.CreateVideoConfig();
        Assert.SkipUnless(backend.IsConfigSupported(config), $"The codec '{fixture.Codec}' is not supported by this machine");

        var frames = DecodeAll(backend, config, fixture.VideoChunks());
        AssertVideoFrames(frames, VideoPixelFormat.BGRA);
    }

    [Theory]
    [InlineData("h264.mp4")]
    [InlineData("hevc.mp4")]
    public void DecodeVideo_AnnexB(string name)
    {
        var fixture = MediaFixture.Load(name);
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = new VideoDecoderConfig { Codec = fixture.Codec };
        Assert.SkipUnless(backend.IsConfigSupported(config), $"The codec '{fixture.Codec}' is not supported by this machine");

        // Without a description, the chunks are in the Annex B format, and the key frames have the parameter sets
        var isHevc = name.StartsWith("hevc", StringComparison.Ordinal);
        var parameterSets = ReadParameterSets(fixture.Description!, isHevc);
        var chunks = fixture.Packets.Select(packet => new EncodedVideoChunk(new EncodedVideoChunkInit
        {
            Type = packet.IsKey ? EncodedVideoChunkType.Key : EncodedVideoChunkType.Delta,
            Timestamp = packet.Timestamp,
            Data = ToAnnexB(packet.Data, packet.IsKey ? parameterSets : []),
        }));

        var frames = DecodeAll(backend, config, chunks);
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [InlineData("h264.mp4")]
    [InlineData("hevc.mp4")]
    public void DecodeVideo_AnnexB_RepeatedParameterSets(string name)
    {
        var fixture = MediaFixture.Load(name);
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = new VideoDecoderConfig { Codec = fixture.Codec };
        Assert.SkipUnless(backend.IsConfigSupported(config), $"The codec '{fixture.Codec}' is not supported by this machine");

        // A stream can repeat its parameter sets any number of times
        var parameterSets = Enumerable.Repeat(ReadParameterSets(fixture.Description!, name.StartsWith("hevc", StringComparison.Ordinal)), 300).SelectMany(units => units).ToList();
        var chunks = fixture.Packets.Select(packet => new EncodedVideoChunk(new EncodedVideoChunkInit
        {
            Type = packet.IsKey ? EncodedVideoChunkType.Key : EncodedVideoChunkType.Delta,
            Timestamp = packet.Timestamp,
            Data = ToAnnexB(packet.Data, packet.IsKey ? parameterSets : []),
        }));

        AssertVideoFrames(DecodeAll(backend, config, chunks), VideoPixelFormat.NV12);
    }

    // On a small stack, a memory of the stack that depends on the number of parameter sets ends the process
    private static Exception? RecordOnSmallStack(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() => exception = Record.Exception(action), maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();
        return exception;
    }

    [Theory]
    [InlineData(false, 7, 32)]
    [InlineData(false, 8, 256)]
    [InlineData(true, 32, 16)]
    [InlineData(true, 33, 16)]
    [InlineData(true, 34, 64)]
    public void ParameterSets_AreLimitedByTheFormat(bool isHevc, int type, int limit)
    {
        // The repeated parameter sets are not counted
        var units = Enumerable.Range(0, limit * 2).Select(i => CreateUnit(i % limit)).ToList();
        Assert.Equal(limit, ParameterSets.FromUnits(isHevc, units)!.Units.Count);
        Assert.Throws<InvalidDataException>(() => ParameterSets.FromUnits(isHevc, [.. units, CreateUnit(limit)]));

        ReadOnlyMemory<byte> CreateUnit(int id) => new byte[] { (byte)(isHevc ? type << 1 : type), 1, (byte)(id >> 7), (byte)(id | 0x80) };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DecodeVideo_DescriptionWithManyParameterSets_Throws(bool emptyUnits)
    {
        var fixture = MediaFixture.Load("hevc.mp4");
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = new VideoDecoderConfig { Codec = fixture.Codec };
        Assert.SkipUnless(OperatingSystem.IsMacOS() && backend.IsConfigSupported(config), "The parameter sets are read by the library with VideoToolbox");

        // An HEVCDecoderConfigurationRecord with 130,000 video parameter sets, then the ones of the fixture
        const int Count = 130_000;
        var valid = fixture.Description!;
        List<byte> description = [.. valid.AsSpan(0, 22), (byte)(valid[22] + 2)];
        for (var i = 0; i < Count; i++)
        {
            if (i % (Count / 2) == 0)
            {
                description.AddRange([32, Count / 2 >> 8, Count / 2 & 0xFF]);
            }

            description.AddRange(emptyUnits ? [0, 0] : [0, 5, 0x40, 1, (byte)(i >> 16), (byte)(i >> 8), (byte)i]);
        }

        description.AddRange(valid.AsSpan(23));
        config = new VideoDecoderConfig { Codec = fixture.Codec, Description = description.ToArray() };
        var exception = RecordOnSmallStack(() =>
        {
            using var decoder = backend.CreateVideoDecoder(config)!;
            decoder.Decode(fixture.VideoChunks().First());
        });

        Assert.IsType<InvalidDataException>(exception);
    }

    [Theory]
    [InlineData("h264.mp4", 0x68)]
    [InlineData("hevc.mp4", 0x44)]
    public void DecodeVideo_AnnexBWithManyParameterSets_Throws(string name, byte unitType)
    {
        var fixture = MediaFixture.Load(name);
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = new VideoDecoderConfig { Codec = fixture.Codec };
        Assert.SkipUnless(OperatingSystem.IsMacOS() && backend.IsConfigSupported(config), "The parameter sets are read by the library with VideoToolbox");

        var data = new List<byte>();
        for (var i = 0; i < 130_000; i++)
        {
            data.AddRange([0, 0, 1, unitType, 1, (byte)((i >> 14) | 0x80), (byte)((i >> 7) | 0x80), (byte)(i | 0x80)]);
        }

        data.AddRange(ToAnnexB(fixture.Packets[0].Data, ReadParameterSets(fixture.Description!, name.StartsWith("hevc", StringComparison.Ordinal))));
        var exception = RecordOnSmallStack(() =>
        {
            using var decoder = backend.CreateVideoDecoder(config)!;
            decoder.Decode(new EncodedVideoChunk(new EncodedVideoChunkInit { Type = EncodedVideoChunkType.Key, Timestamp = 0, Data = data.ToArray() }));
        });

        Assert.IsType<InvalidDataException>(exception);
    }

    [Theory]
    [MemberData(nameof(VideoFixtures))]
    public void DecodeVideo_ResetThenDecodeAgain(string name)
    {
        var fixture = MediaFixture.Load(name);
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = fixture.CreateVideoConfig();
        Assert.SkipUnless(backend.IsConfigSupported(config), $"The codec '{fixture.Codec}' is not supported by this machine");

        using var decoder = backend.CreateVideoDecoder(config)!;
        foreach (var chunk in fixture.VideoChunks().Take(3))
        {
            foreach (var frame in decoder.Decode(chunk))
            {
                frame.Close();
            }
        }

        decoder.Reset();
        var frames = new List<VideoFrame>();
        foreach (var chunk in fixture.VideoChunks())
        {
            frames.AddRange(decoder.Decode(chunk));
        }

        frames.AddRange(decoder.Flush());
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [MemberData(nameof(VideoFixtures))]
    public void DecodeVideo_InvalidData_Throws(string name)
    {
        var fixture = MediaFixture.Load(name);
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = fixture.CreateVideoConfig();
        Assert.SkipUnless(backend.IsConfigSupported(config), $"The codec '{fixture.Codec}' is not supported by this machine");

        using var decoder = backend.CreateVideoDecoder(config)!;
        var garbage = Enumerable.Range(0, 64).Select(i => (byte)((i * 73) + 11)).ToArray();
        var exception = Record.Exception(() =>
        {
            decoder.Decode(new EncodedVideoChunk(new EncodedVideoChunkInit { Type = EncodedVideoChunkType.Key, Timestamp = 0, Data = garbage }));
            decoder.Flush();
        });

        // A decoder may conceal the errors, but it must not crash: when it reports them, it throws InvalidDataException
        Assert.True(exception is null or InvalidDataException, exception?.ToString());
    }

    [Theory]
    [MemberData(nameof(VideoFixtures))]
    public void DecodeVideo_HardwareDecoderFails_DecodesTheFramesAgain(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        // A delta frame fails, as on the paravirtualized hardware decoder of a virtual machine: AVC and HEVC switch to the
        // software decoder, VP9 and AV1 create a new hardware session
        var frames = DecodeWithFrameErrors(name, [(Chunk: 3, Errors: 1)]);
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [InlineData("h264.mp4")]
    [InlineData("hevc.mp4")]
    public void DecodeVideo_HardwareDecoderFailsBeforeTheSimulatedError_DecodesTheFramesAgain(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        // The first error switches to the software decoder, on which the errors of the hardware decoder are not simulated
        var frames = DecodeWithFrameErrors(name, [(Chunk: 0, Errors: 1), (Chunk: 3, Errors: 1)]);
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [InlineData("vp9.webm")]
    [InlineData("av1.mp4")]
    public void DecodeVideo_HardwareOnlyDecoderFailsSeveralTimes_DecodesTheFramesAgain(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        // VP9 and AV1 have no software decoder: each error creates a new hardware session
        var frames = DecodeWithFrameErrors(name, [(Chunk: 0, Errors: 1), (Chunk: 4, Errors: 1), (Chunk: 6, Errors: 1)]);
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [InlineData("vp9.webm")]
    [InlineData("av1.mp4")]
    public void DecodeVideo_NewHardwareSessionFails_Throws(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        // The new session fails on the frames that the previous one failed on: the stream is invalid
        var exception = Assert.Throws<InvalidDataException>(() => DecodeWithFrameErrors(name, [(Chunk: 3, Errors: 2)]));
        Assert.Contains("VideoToolbox cannot decode a frame", exception.Message, StringComparison.Ordinal);
    }

    // The host of a virtual machine does not answer in time. Each test has its own decoder, because the first timeout switches
    // AVC and HEVC to the software decoder, on which the next ones are not simulated. A single timeout for a chunk: the
    // hardware decoder of the machine that runs the tests can have real ones
    [Theory]
    [MemberData(nameof(VideoFixtures))]
    public void DecodeVideo_HostTimeoutOfTheFirstSession_DecodesTheFrames(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        var frames = DecodeWithErrors(name, (decoder, index) => decoder.SimulatedSessionTimeouts = index is 0 ? 1 : 0);
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [MemberData(nameof(VideoFixtures))]
    public void DecodeVideo_HostTimeoutOfAFrame_DecodesTheFramesAgain(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        var frames = DecodeWithErrors(name, (decoder, index) =>
        {
            decoder.SimulatedFrameErrors = index is 3 ? 1 : 0;
            decoder.SimulatedFrameStatus = Apple.AppleVideoDecoder.KVTParavirtualizationTimeoutErr;
        });
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [InlineData("vp9.webm")]
    [InlineData("av1.mp4")]
    public void DecodeVideo_HostTimeoutOfTheNewSession_DecodesTheFramesAgain(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        // VP9 and AV1 only: the session that replaces the failed one is a software session for AVC and HEVC
        var frames = DecodeWithErrors(name, (decoder, index) =>
        {
            decoder.SimulatedFrameErrors = index is 5 ? 1 : 0;
            decoder.SimulatedSessionTimeouts = index is 5 ? 1 : 0;
        });
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [InlineData("h264.mp4")]
    [InlineData("hevc.mp4")]
    public void DecodeVideo_HostNeverCreatesTheHardwareSession_UsesTheSoftwareDecoder(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        var frames = DecodeWithErrors(name, (decoder, _) => decoder.SimulatedSessionTimeouts = 100);
        AssertVideoFrames(frames, VideoPixelFormat.NV12);
    }

    [Theory]
    [InlineData("vp9.webm")]
    [InlineData("av1.mp4")]
    public void DecodeVideo_HostNeverCreatesTheSession_Throws(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        Apple.AppleVideoDecoder? appleDecoder = null;
        var exception = Assert.Throws<InvalidDataException>(() => DecodeWithErrors(name, (decoder, _) =>
        {
            appleDecoder = decoder;
            decoder.SimulatedSessionTimeouts = 100;
        }));
        Assert.Contains("-19092", exception.Message, StringComparison.Ordinal);
        Assert.Equal(100 - Apple.AppleVideoDecoder.MaxTimeoutsPerChunk, appleDecoder!.SimulatedSessionTimeouts);
    }

    [Theory]
    [InlineData("vp9.webm")]
    [InlineData("av1.mp4")]
    public void DecodeVideo_HostNeverDecodesTheFrame_Throws(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The decoders of VideoToolbox only simulate the errors of a hardware decoder");
        }

        Apple.AppleVideoDecoder? appleDecoder = null;
        var exception = Assert.Throws<InvalidDataException>(() => DecodeWithErrors(name, (decoder, index) =>
        {
            appleDecoder = decoder;
            decoder.SimulatedFrameErrors = index is 3 ? 100 : 0;
            decoder.SimulatedFrameStatus = Apple.AppleVideoDecoder.KVTParavirtualizationTimeoutErr;
        }));
        Assert.Contains("-19092", exception.Message, StringComparison.Ordinal);

        // The real timeouts of a virtual machine count too
        Assert.InRange(appleDecoder!.SimulatedFrameErrors, 100 - Apple.AppleVideoDecoder.MaxTimeoutsPerChunk, 99);
    }

    [Theory]
    [MemberData(nameof(AudioFixtures))]
    public void DecodeAudio(string name)
    {
        var fixture = MediaFixture.Load(name);
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = fixture.CreateAudioConfig();
        Assert.SkipUnless(backend.IsConfigSupported(config), $"The codec '{fixture.Codec}' is not supported by this machine");

        using var decoder = backend.CreateAudioDecoder(config)!;
        var outputs = new List<AudioData>();
        foreach (var chunk in fixture.AudioChunks())
        {
            outputs.AddRange(decoder.Decode(chunk));
        }

        outputs.AddRange(decoder.Flush());
        AssertSine(outputs, fixture.SampleRate);
    }

    [Fact]
    public void DecodeAudio_AdtsWithoutDescription()
    {
        var fixture = MediaFixture.Load("aac.m4a");
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = new AudioDecoderConfig { Codec = fixture.Codec, SampleRate = fixture.SampleRate, NumberOfChannels = fixture.NumberOfChannels };
        Assert.SkipUnless(backend.IsConfigSupported(config), $"The codec '{fixture.Codec}' is not supported by this machine");

        using var decoder = backend.CreateAudioDecoder(config)!;
        var outputs = new List<AudioData>();
        foreach (var packet in fixture.Packets)
        {
            outputs.AddRange(decoder.Decode(new EncodedAudioChunk(new EncodedAudioChunkInit
            {
                Type = EncodedAudioChunkType.Key,
                Timestamp = packet.Timestamp,
                Data = ToAdts(packet.Data, fixture.Description!),
            })));
        }

        outputs.AddRange(decoder.Flush());
        AssertSine(outputs, fixture.SampleRate);
    }

    [Theory]
    [InlineData("pcm-s16", 2, AudioSampleFormat.S16)]
    [InlineData("pcm-u8", 1, AudioSampleFormat.U8)]
    [InlineData("pcm-s24", 3, AudioSampleFormat.S32)]
    [InlineData("pcm-f32", 4, AudioSampleFormat.F32)]
    [InlineData("ulaw", 1, AudioSampleFormat.S16)]
    [InlineData("alaw", 1, AudioSampleFormat.S16)]
    public void DecodeAudio_Pcm(string codec, int bytesPerSample, AudioSampleFormat expectedFormat)
    {
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = new AudioDecoderConfig { Codec = codec, SampleRate = 8000, NumberOfChannels = 2 };
        Assert.True(backend.IsConfigSupported(config));

        using var decoder = backend.CreateAudioDecoder(config)!;
        var output = Assert.Single(decoder.Decode(new EncodedAudioChunk(new EncodedAudioChunkInit { Type = EncodedAudioChunkType.Key, Timestamp = 1000, Data = new byte[bytesPerSample * 2 * 10] })));
        Assert.Equal(expectedFormat, output.Format);
        Assert.Equal(10u, output.NumberOfFrames);
        Assert.Equal(2u, output.NumberOfChannels);
        Assert.Equal(1000, output.Timestamp);
    }

    [Fact]
    public void DecodeAudio_FlacChunkLargerThanTheMaximumDecodedSize_Throws()
    {
        // A STREAMINFO block of 8 channels of 16 bits at 48 kHz, and frames of 34 bytes that hold 65536 samples of 8 channels:
        // each one is 2 MB of 32-bit samples
        var streamInfo = new byte[34];
        BinaryPrimitives.WriteUInt64BigEndian(streamInfo.AsSpan(10), (48000UL << 44) | (7UL << 41) | (15UL << 36));
        byte[] frame = [0xFF, 0xF8, 0x70, 0x70, 0, 0xFF, 0xFF, 0, .. new byte[8 * 3], 0, 0];
        using var decoder = FlacAudioDecoder.Create([.. "fLaC"u8, 0x80, 0, 0, 34, .. streamInfo]);
        Assert.NotNull(decoder);
        decoder.MaxDecodedSize = 4 * 1024 * 1024;
        var output = Assert.Single(decoder.Decode(CreateChunk(2)));
        Assert.Equal((2u * 65536, 8u), (output.NumberOfFrames, output.NumberOfChannels));
        output.Close();
        Assert.Throws<InvalidDataException>(() => decoder.Decode(CreateChunk(3)));

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => decoder.Decode(CreateChunk(100)));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 32 * 1024 * 1024);

        EncodedAudioChunk CreateChunk(int frameCount) => new(new EncodedAudioChunkInit { Type = EncodedAudioChunkType.Key, Timestamp = 0, Data = Enumerable.Repeat(frame, frameCount).SelectMany(bytes => bytes).ToArray() });
    }

    [Fact]
    public void DecodeAudio_PcmChunkLargerThanTheMaximumDecodedSize_Throws()
    {
        using var decoder = new PcmAudioDecoder(MediaCodec.Ulaw, sampleRate: 8000, channels: 2) { MaxDecodedSize = 800 };
        Assert.Equal(100u, Assert.Single(decoder.Decode(CreateChunk(200))).NumberOfFrames);
        Assert.Throws<InvalidDataException>(() => decoder.Decode(CreateChunk(202)));

        static EncodedAudioChunk CreateChunk(int length) => new(new EncodedAudioChunkInit { Type = EncodedAudioChunkType.Key, Timestamp = 0, Data = new byte[length] });
    }

    [Fact]
    public void IsConfigSupported_RejectsInvalidCodecStrings()
    {
        var backend = CreateBackend(new SystemMediaCodecOptions());
        Assert.False(backend.IsConfigSupported(new VideoDecoderConfig { Codec = "vp9" }));
        Assert.False(backend.IsConfigSupported(new VideoDecoderConfig { Codec = "opus" }));
        Assert.False(backend.IsConfigSupported(new AudioDecoderConfig { Codec = "avc1.64000a", SampleRate = 48000, NumberOfChannels = 2 }));
        Assert.Null(backend.CreateVideoDecoder(new VideoDecoderConfig { Codec = "unknown" }));
    }

    [Fact]
    public void BrowsingContextOptions_DecodeTheMediaElements()
    {
        #region SystemMediaCodecBackend_BrowsingContextOptions
        // The codecs of the operating system, or null on an operating system without codec library
        var codecs = SystemMediaCodecBackend.Create();
        var options = new Dom.BrowsingContextOptions
        {
            // WebCodecs, MediaRecorder, MediaCapabilities and decodeAudioData()
            MediaCodecs = codecs,

            // The media elements: the resources whose codecs the operating system decodes are decoded, the other ones are only read
            MediaBackend = codecs is null
                ? MetadataMediaBackend.Instance
                : MediaBackend.Combine(new DecodingMediaBackend(codecs), MetadataMediaBackend.Instance),
        };
        #endregion

        Assert.NotNull(options.MediaBackend);
    }

    [Theory]
    [MemberData(nameof(VideoFixtures))]
    public void DecodingMediaBackend_GivesTheFrameOfThePosition(string name)
    {
        var codecs = CreateBackend(new SystemMediaCodecOptions());
        Assert.SkipUnless(codecs.IsConfigSupported(MediaFixture.Load(name).CreateVideoConfig()), "The operating system has no decoder for " + name);

        var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
        var resource = new MediaResource("https://example.com/" + name, contentType: null, content, isComplete: true, isVideoElement: true, TimeProvider.System);
        using var player = new DecodingMediaBackend(codecs).CreatePlayer(resource);
        Assert.NotNull(player);
        Assert.True(player.ProvidesVideoFrames);

        foreach (var index in new[] { 0, 4, 9, 2, 7 })
        {
            player.Seek((index * 0.04) + 0.01);
            var frame = player.GetVideoFrame();
            Assert.True(frame is not null, $"No frame {index}; player error: {player.Error} {player.ErrorMessage}");
            Assert.Equal((64, 64), (frame.Width, frame.Height));
            var pixels = frame.Pixels.ToArray();
            var gray = 16 + (20 * index);
            AssertPixel(pixels, 16, 16, gray, gray, gray, $"frame {index}, top left");
            AssertPixel(pixels, 48, 48, 0, 0, 255, $"frame {index}, bottom right");
        }
    }

    // The resource is not played, as when no codec is available, instead of an exception in the event loop
    [Theory]
    [InlineData("h264.mp4", "avcC", 5)]
    [InlineData("hevc.mp4", "hvcC", 22)]
    public void DecodingMediaBackend_InvalidDescription_GivesNoPlayer(string name, string box, int parameterSetCountOffset)
    {
        var codecs = CreateBackend(new SystemMediaCodecOptions());
        Assert.SkipUnless(OperatingSystem.IsMacOS() && codecs.IsConfigSupported(MediaFixture.Load(name).CreateVideoConfig()), "The parameter sets are read by the library with VideoToolbox");

        // More parameter sets than the box has
        var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
        content[content.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(box)) + 4 + parameterSetCountOffset] = 0xFF;
        var resource = new MediaResource("https://example.com/" + name, contentType: null, content, isComplete: true, isVideoElement: true, TimeProvider.System);
        Assert.Null(new DecodingMediaBackend(codecs).CreatePlayer(resource));
    }

    [Theory]
    [MemberData(nameof(AudioFixtures))]
    public void DecodingMediaBackend_GivesTheAudio(string name)
    {
        var codecs = CreateBackend(new SystemMediaCodecOptions());
        Assert.SkipUnless(codecs.IsConfigSupported(MediaFixture.Load(name).CreateAudioConfig()), "The operating system has no decoder for " + name);

        var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
        var resource = new MediaResource("https://example.com/" + name, contentType: null, content, isComplete: true, isVideoElement: false, TimeProvider.System);
        using var player = new DecodingMediaBackend(codecs).CreatePlayer(resource);
        Assert.NotNull(player);

        // 100ms from the middle of the sine of 1 kHz, amplitude 1/8
        var channels = player.AudioChannelCount;
        var samples = new float[player.AudioSampleRate / 10 * channels];
        player.ReadAudio(player.AudioSampleRate / 5, samples);
        var rms = Math.Sqrt(samples.Average(sample => (double)sample * sample));
        Assert.True(rms is > 0.08 and < 0.097, $"RMS {rms}");
    }

    [Theory]
    [MemberData(nameof(AudioFixtures))]
    public void DecodeAudioData_DecodesWithTheCodecs(string name)
    {
        var codecs = CreateBackend(new SystemMediaCodecOptions());
        Assert.SkipUnless(codecs.IsConfigSupported(MediaFixture.Load(name).CreateAudioConfig()), "The operating system has no decoder for " + name);

        var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
        var decoded = WebAudio.Decoding.AudioDecoder.Decode(content, 48000, codecs);
        Assert.Equal(48000f, decoded.SampleRate);
        Assert.Equal(2, decoded.Channels.Length);

        // 0.5 second of audio, with the padding of the last packet of some codecs
        var duration = decoded.Channels[0].Length / 48000.0;
        Assert.True(duration is >= 0.49 and < 0.6, $"Duration {duration}");
        var rms = Math.Sqrt(decoded.Channels[0].AsSpan(4800, 9600).ToArray().Average(sample => (double)sample * sample));
        Assert.True(rms is > 0.08 and < 0.097, $"RMS {rms}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VideoElement_PaintsTheColorOfTheSeekedSegment(bool preferSoftwareDecoding)
    {
        // h264-colors.mp4 (tools/Meziantou.Framework.WebPlatform.MediaFixtures): 4 segments of 1 second, green, blue, red, white, with B-frames and a key frame per
        // second. A <video> element decodes it with the H.264 decoder of the operating system and paints the frame of its
        // position in the screenshot of the page
        var codecs = CreateBackend(new SystemMediaCodecOptions { PreferSoftwareDecoding = preferSoftwareDecoding });
        Assert.SkipUnless(codecs.IsConfigSupported(new VideoDecoderConfig { Codec = "avc1.4d000a" }), "The machine has no H.264 decoder");

        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            Viewport = new ViewportOptions { Width = 128, Height = 128 },
            RenderingBackend = new ImagingRenderingBackend(),
            MediaBackend = MediaBackend.Combine(new DecodingMediaBackend(codecs), MetadataMediaBackend.Instance),
        });
        await context.NavigateAsync("https://example.com/", _ => "<style>body { margin: 0; background: black }</style><video style='display: block; width: 128px; height: 128px'></video>");
        var video = (HtmlVideoElement)context.Document.QuerySelector("video")!;
        video.SrcObject = new Dom.FileApi.Blob([File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "h264-colors.mp4"))]);
        await context.EventLoop.RunUntilIdleAsync();
        Assert.Equal(HtmlMediaElement.HaveEnoughData, video.ReadyState);
        Assert.Equal(4, video.Duration, 0.01);
        Assert.Equal((64u, 64u), (video.VideoWidth, video.VideoHeight));

        // Forward through every segment, then backward to segments that start from an earlier key frame
        (double Time, Rgba32 Color)[] positions =
        [
            (0.5, new Rgba32(0, 255, 0)),
            (1.5, new Rgba32(0, 0, 255)),
            (2.5, new Rgba32(255, 0, 0)),
            (3.5, new Rgba32(255, 255, 255)),
            (1.05, new Rgba32(0, 0, 255)),
            (0.95, new Rgba32(0, 255, 0)),
            (2.95, new Rgba32(255, 0, 0)),
        ];
        foreach (var (time, color) in positions)
        {
            video.CurrentTime = time;
            await context.EventLoop.RunUntilIdleAsync();
            Assert.False(video.Seeking);

            await AssertVideoColorAsync(context, color, time);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VideoElement_PlaybackPaintsTheFramesInOrder(bool preferSoftwareDecoding)
    {
        // h264-colors.mp4 played with a fake clock: every step, the position advances with the clock and the screenshot
        // shows the color of the segment of the position. The steps of 350 ms keep the positions at least 50 ms (half a
        // frame) away from the changes of color
        var codecs = CreateBackend(new SystemMediaCodecOptions { PreferSoftwareDecoding = preferSoftwareDecoding });
        Assert.SkipUnless(codecs.IsConfigSupported(new VideoDecoderConfig { Codec = "avc1.4d000a" }), "The machine has no H.264 decoder");

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            Viewport = new ViewportOptions { Width = 128, Height = 128 },
            RenderingBackend = new ImagingRenderingBackend(),
            MediaBackend = MediaBackend.Combine(new DecodingMediaBackend(codecs), MetadataMediaBackend.Instance),
            TimeProvider = clock,
        });
        await context.NavigateAsync("https://example.com/", _ => "<style>body { margin: 0; background: black }</style><video style='display: block; width: 128px; height: 128px'></video>");
        var video = (HtmlVideoElement)context.Document.QuerySelector("video")!;
        video.SrcObject = new Dom.FileApi.Blob([File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "h264-colors.mp4"))]);
        await context.EventLoop.RunUntilIdleAsync();
        Assert.Equal(HtmlMediaElement.HaveEnoughData, video.ReadyState);
        await AssertVideoColorAsync(context, SegmentColors[0], video.CurrentTime);

        var play = video.Play();
        await context.EventLoop.RunUntilIdleAsync();
        await play;
        Assert.False(video.Paused);

        var shownSegments = new List<int>();
        var previousTime = video.CurrentTime;
        for (var step = 1; step <= 11; step++)
        {
            await AdvanceAsync(context, clock, TimeSpan.FromMilliseconds(350));
            var time = video.CurrentTime;
            Assert.InRange(time, previousTime + 0.3, previousTime + 0.4);
            previousTime = time;

            var segment = (int)Math.Floor(time);
            await AssertVideoColorAsync(context, SegmentColors[segment], time);
            if (shownSegments.Count == 0 || shownSegments[^1] != segment)
            {
                shownSegments.Add(segment);
            }
        }

        Assert.Equal([0, 1, 2, 3], shownSegments);
        Assert.False(video.Ended);
        Assert.InRange(video.GetVideoPlaybackQuality().TotalVideoFrames, 2u, 40u);

        // At the end, the element stops on the last frame
        await AdvanceAsync(context, clock, TimeSpan.FromMilliseconds(350));
        Assert.True(video.Ended);
        Assert.True(video.Paused);
        Assert.Equal(4, video.CurrentTime, 0.01);
        await AssertVideoColorAsync(context, SegmentColors[3], video.CurrentTime);
    }

    /// <summary>The colors of the segments of 1 second of h264-colors.mp4 (<c>segmentColors</c> of tools/Meziantou.Framework.WebPlatform.MediaFixtures).</summary>
    private static readonly Rgba32[] SegmentColors = [new(0, 255, 0), new(0, 0, 255), new(255, 0, 0), new(255, 255, 255)];

    /// <summary>Checks the color of the center and two corners of the 128x128 video in the screenshot of the page.</summary>
    /// <remarks>
    /// H.264 is lossy and the decoders convert YUV to RGB a little differently: each channel may differ by 12. A decoder
    /// that fails while the screenshot is painted reports the error to the element in a task: the loop runs it before the
    /// error is read, so that the message of a failure gives it.
    /// </remarks>
    private static async Task AssertVideoColorAsync(BrowsingContext context, Rgba32 color, double time)
    {
        using var screenshot = context.TakeScreenshot();
        await context.EventLoop.RunUntilIdleAsync();
        var error = ((HtmlVideoElement)context.Document.QuerySelector("video")!).Error;
        foreach (var (x, y) in new[] { (64, 64), (8, 8), (120, 120) })
        {
            var pixel = screenshot.Frames[0][x, y];
            Assert.True(
                Math.Abs(pixel.R - color.R) <= 12 && Math.Abs(pixel.G - color.G) <= 12 && Math.Abs(pixel.B - color.B) <= 12 && pixel.A == 255,
                $"At {time}s, the pixel ({x}, {y}) is ({pixel.R}, {pixel.G}, {pixel.B}, {pixel.A}), expected ({color.R}, {color.G}, {color.B}); media error: {(error is null ? "none" : $"{error.Code} {error.Message}")}");
        }
    }

    /// <summary>Runs the tasks and the timers of the event loop for a duration of the fake clock.</summary>
    private static async Task AdvanceAsync(BrowsingContext context, FakeTimeProvider clock, TimeSpan duration)
    {
        var eventLoop = context.EventLoop;
        var remaining = duration;
        while (remaining > TimeSpan.Zero)
        {
            // The tasks may queue timers: the next timer is computed once the loop is idle
            await eventLoop.RunUntilIdleAsync();
            var next = eventLoop.PromoteDueTimers();
            if (next is null || next.Value > remaining)
                break;

            if (next.Value > TimeSpan.Zero)
            {
                clock.Advance(next.Value);
                remaining -= next.Value;
            }
        }

        if (remaining > TimeSpan.Zero)
        {
            clock.Advance(remaining);
        }

        eventLoop.PromoteDueTimers();
        await eventLoop.RunUntilIdleAsync();
    }

    private static MediaCodecBackend CreateBackend(SystemMediaCodecOptions options)
    {
        var backend = SystemMediaCodecBackend.Create(options);
        Assert.SkipWhen(backend is null, "The operating system has no codec library");
        return backend;
    }

    private static List<VideoFrame> DecodeAll(MediaCodecBackend backend, VideoDecoderConfig config, IEnumerable<EncodedVideoChunk> chunks)
    {
        using var decoder = backend.CreateVideoDecoder(config);
        Assert.NotNull(decoder);
        var frames = new List<VideoFrame>();
        foreach (var chunk in chunks)
        {
            frames.AddRange(decoder.Decode(chunk));
        }

        frames.AddRange(decoder.Flush());
        return frames;
    }

    // Decodes a fixture with the default options, and makes the next frames of some chunks fail
    [SupportedOSPlatform("macos")]
    private static List<VideoFrame> DecodeWithFrameErrors(string name, (int Chunk, int Errors)[] errors)
    {
        return DecodeWithErrors(name, (decoder, index) =>
        {
            foreach (var (errorChunk, count) in errors)
            {
                if (errorChunk == index)
                {
                    decoder.SimulatedFrameErrors = count;
                }
            }
        });
    }

    // Decodes a fixture with the default options, and calls a method with the index of each chunk before it is decoded
    [SupportedOSPlatform("macos")]
    private static List<VideoFrame> DecodeWithErrors(string name, Action<Apple.AppleVideoDecoder, int> configureChunk)
    {
        var fixture = MediaFixture.Load(name);
        var backend = CreateBackend(new SystemMediaCodecOptions());
        var config = fixture.CreateVideoConfig();
        Assert.SkipUnless(backend.IsConfigSupported(config), $"The codec '{fixture.Codec}' is not supported by this machine");

        using var decoder = backend.CreateVideoDecoder(config);
        var appleDecoder = Assert.IsType<Apple.AppleVideoDecoder>(decoder);
        var frames = new List<VideoFrame>();
        var index = 0;
        foreach (var chunk in fixture.VideoChunks())
        {
            configureChunk(appleDecoder, index);
            frames.AddRange(appleDecoder.Decode(chunk));
            index++;
        }

        frames.AddRange(appleDecoder.Flush());
        return frames;
    }

    private static void AssertVideoFrames(List<VideoFrame> frames, VideoPixelFormat expectedFormat)
    {
        Assert.Equal(VideoTimestamps, frames.Select(frame => frame.Timestamp));
        for (var i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            Assert.Equal(expectedFormat, frame.Format);
            Assert.Equal(64u, frame.DisplayWidth);
            Assert.Equal(64u, frame.DisplayHeight);

            var options = new VideoFrameCopyToOptions { Format = VideoPixelFormat.RGBA };
            var pixels = new byte[frame.AllocationSize(options)];
            frame.CopyPixelsTo(pixels, options);
            var gray = 16 + (20 * i);
            AssertPixel(pixels, 16, 16, gray, gray, gray, $"frame {i}, top left");
            AssertPixel(pixels, 48, 16, 255, 0, 0, $"frame {i}, top right");
            AssertPixel(pixels, 16, 48, 0, 255, 0, $"frame {i}, bottom left");
            AssertPixel(pixels, 48, 48, 0, 0, 255, $"frame {i}, bottom right");
            frame.Close();
        }
    }

    private static void AssertPixel(byte[] pixels, int x, int y, int red, int green, int blue, string location)
    {
        // Lossy codecs, chroma subsampling and the YUV conversion: a tolerance of a few units
        const int Tolerance = 24;
        var index = ((y * 64) + x) * 4;
        var actual = (pixels[index], pixels[index + 1], pixels[index + 2]);
        Assert.True(
            Math.Abs(actual.Item1 - red) <= Tolerance && Math.Abs(actual.Item2 - green) <= Tolerance && Math.Abs(actual.Item3 - blue) <= Tolerance,
            $"{location}: expected ({red}, {green}, {blue}), actual {actual}");
    }

    private static void AssertSine(List<AudioData> outputs, uint expectedSampleRate)
    {
        Assert.NotEmpty(outputs);
        var samples = new List<float>();
        foreach (var output in outputs)
        {
            Assert.Equal(2u, output.NumberOfChannels);
            Assert.Equal((float)expectedSampleRate, output.SampleRate);
            var buffer = new byte[output.NumberOfFrames * sizeof(float)];
            output.CopyTo(buffer, new AudioDataCopyToOptions { PlaneIndex = 0, Format = AudioSampleFormat.F32Planar });
            for (var i = 0; i < buffer.Length; i += sizeof(float))
            {
                samples.Add(System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(i)));
            }

            output.Close();
        }

        for (var i = 1; i < outputs.Count; i++)
        {
            Assert.True(outputs[i].Timestamp > outputs[i - 1].Timestamp);
        }

        // 0.5 second, with the priming and the padding of the encoders
        var duration = samples.Count / (double)expectedSampleRate;
        Assert.InRange(duration, 0.45, 0.6);

        // The middle of the signal: a sine of amplitude 1/8 has a root mean square of 0.0884
        var middle = samples.Skip(samples.Count / 4).Take(samples.Count / 2).ToArray();
        var rms = Math.Sqrt(middle.Sum(sample => (double)sample * sample) / middle.Length);
        Assert.InRange(rms, 0.08, 0.097);
    }

    private static List<byte[]> ReadParameterSets(byte[] description, bool isHevc)
    {
        var result = new List<byte[]>();
        if (!isHevc)
        {
            var index = 5;
            for (var list = 0; list < 2; list++)
            {
                var count = list == 0 ? description[index++] & 0x1F : description[index++];
                for (var i = 0; i < count; i++)
                {
                    var length = BinaryPrimitives.ReadUInt16BigEndian(description.AsSpan(index));
                    result.Add(description.AsSpan(index + 2, length).ToArray());
                    index += 2 + length;
                }
            }

            return result;
        }

        var position = 23;
        for (var array = 0; array < description[22]; array++)
        {
            var count = BinaryPrimitives.ReadUInt16BigEndian(description.AsSpan(position + 1));
            position += 3;
            for (var i = 0; i < count; i++)
            {
                var length = BinaryPrimitives.ReadUInt16BigEndian(description.AsSpan(position));
                result.Add(description.AsSpan(position + 2, length).ToArray());
                position += 2 + length;
            }
        }

        return result;
    }

    private static byte[] ToAnnexB(byte[] lengthPrefixed, List<byte[]> parameterSets)
    {
        var result = new List<byte>();
        foreach (var unit in parameterSets)
        {
            result.AddRange([0, 0, 0, 1]);
            result.AddRange(unit);
        }

        var index = 0;
        while (index < lengthPrefixed.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(lengthPrefixed.AsSpan(index));
            result.AddRange([0, 0, 0, 1]);
            result.AddRange(lengthPrefixed.AsSpan(index + 4, length).ToArray());
            index += 4 + length;
        }

        return [.. result];
    }

    private static byte[] ToAdts(byte[] packet, byte[] audioSpecificConfig)
    {
        var objectType = audioSpecificConfig[0] >> 3;
        var frequencyIndex = ((audioSpecificConfig[0] & 7) << 1) | (audioSpecificConfig[1] >> 7);
        var channels = (audioSpecificConfig[1] >> 3) & 0xF;
        var length = packet.Length + 7;
        byte[] header =
        [
            0xFF,
            0xF1,
            (byte)(((objectType - 1) << 6) | (frequencyIndex << 2) | (channels >> 2)),
            (byte)(((channels & 3) << 6) | (length >> 11)),
            (byte)((length >> 3) & 0xFF),
            (byte)(((length & 7) << 5) | 0x1F),
            0xFC,
        ];
        return [.. header, .. packet];
    }
}
