using System.Text.Json;
using Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;

namespace Meziantou.Framework.WebPlatform.Tests.MediaContainers;

/// <summary>
/// The demuxers compared with FFmpeg: the fixtures of <c>MediaContainers/Fixtures</c> (<c>tools/Meziantou.Framework.WebPlatform.MediaFixtures</c>) have the packets that
/// FFmpeg demuxes from each file.
/// </summary>
public sealed class MediaDemuxerTests
{
    public static TheoryData<string> Fixtures => ["h264.mp4", "hevc.mp4", "vp8.webm", "vp9.webm", "av1.mp4", "aac.m4a", "mp3.mp3", "opus.ogg", "vorbis.ogg", "flac.flac"];

    internal static string FixturePath(string name) => Path.Combine(TestPaths.Root, "tests", "Meziantou.Framework.WebPlatform.Tests", "MediaContainers", "Fixtures", name);

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Demux_MatchesFFmpeg(string name)
    {
        var expected = ExpectedFixture.Load(name);
        var demuxer = MediaDemuxer.Create(File.ReadAllBytes(FixturePath(name)), isComplete: true);
        Assert.NotNull(demuxer);
        Assert.Null(demuxer.Error);
        Assert.True(demuxer.HasTracks);

        var track = Assert.Single(demuxer.Tracks);
        Assert.Equal(expected.Codec, track.Codec);
        if (track.Codec is "vorbis")
        {
            // FFmpeg replaces the comment header with a shorter one: compare the identification and setup headers
            var expectedHeaders = SplitXiphHeaders(expected.Description!);
            var actualHeaders = SplitXiphHeaders(track.Description!);
            Assert.Equal(expectedHeaders[0], actualHeaders[0]);
            Assert.Equal(expectedHeaders[2], actualHeaders[2]);
            Assert.Equal(3, actualHeaders[1][0]);
        }
        else
        {
            Assert.Equal(expected.Description, track.Description);
        }

        if (expected.CodedWidth > 0)
        {
            Assert.Equal(expected.CodedWidth, track.CodedWidth);
            Assert.Equal(expected.CodedHeight, track.CodedHeight);
        }
        else
        {
            Assert.Equal(expected.SampleRate, track.SampleRate);
            Assert.Equal(expected.NumberOfChannels, track.ChannelCount);
        }

        AssertPackets(expected, ReadAll(demuxer));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Demux_ProgressiveDownload(string name)
    {
        var expected = ExpectedFixture.Load(name);
        var content = File.ReadAllBytes(FixturePath(name));
        MediaDemuxer? demuxer = null;
        var packets = new List<MediaDemuxedPacket>();
        for (var length = 37; ; length = Math.Min(content.Length, length + 97))
        {
            var isComplete = length == content.Length;
            var received = content.AsMemory(0, length);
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
                Assert.Null(demuxer.Error);

                // The end of the packets received is the one of a demuxer that reads the same bytes at once
                foreach (var track in demuxer.Tracks)
                {
                    Assert.Equal(MediaDemuxer.Create(received, isComplete)!.GetAvailableEnd(track.Id), demuxer.GetAvailableEnd(track.Id));
                }

                while (demuxer.TryReadPacket(out var packet) == MediaDemuxerReadStatus.Packet)
                {
                    packets.Add(packet);
                }
            }

            if (isComplete)
                break;
        }

        Assert.NotNull(demuxer);
        Assert.Equal(MediaDemuxerReadStatus.EndOfStream, demuxer.TryReadPacket(out _));
        AssertPackets(expected, packets);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Demux_ReceivedInTwoParts_GivesThePacketsOfTheFile(string name)
    {
        // Every cut of the headers and of the first packets (a FLAC frame header, the end of an MP3 frame...), then a few others
        var expected = ExpectedFixture.Load(name);
        var content = File.ReadAllBytes(FixturePath(name));
        for (var length = 1; length < content.Length; length += length < 512 ? 1 : 211)
        {
            var demuxer = MediaDemuxer.Create(content.AsMemory(0, length), isComplete: false);
            var packets = new List<MediaDemuxedPacket>();
            if (demuxer is null)
            {
                demuxer = MediaDemuxer.Create(content, isComplete: true);
            }
            else
            {
                packets.AddRange(ReadAll(demuxer));
                demuxer.Update(content, isComplete: true);
            }

            Assert.NotNull(demuxer);
            packets.AddRange(ReadAll(demuxer));
            Assert.True(demuxer.Error is null, $"Cut at {length}: {demuxer.Error}");
            Assert.Equal(expected.Packets.Count, packets.Count);
        }
    }

    [Fact]
    public void Demux_InvalidDataAfterValidPackets_IsAnError()
    {
        // A page of an unknown version follows the pages of the Ogg file
        byte[] content = [.. File.ReadAllBytes(FixturePath("opus.ogg")), .. "OggS"u8, 1, .. new byte[22]];
        var demuxer = MediaDemuxer.Create(content, isComplete: true)!;
        Assert.NotEmpty(ReadAll(demuxer));
        Assert.Equal(MediaDemuxerReadStatus.Error, demuxer.TryReadPacket(out _));
        Assert.NotNull(demuxer.Error);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Seek_RestartsAtPrecedingKeyPacket(string name)
    {
        var expected = ExpectedFixture.Load(name);
        var demuxer = MediaDemuxer.Create(File.ReadAllBytes(FixturePath(name)), isComplete: true)!;
        var all = ReadAll(demuxer);
        var target = all[all.Count / 2].Timestamp;

        Assert.True(demuxer.Seek(target));
        Assert.Equal(MediaDemuxerReadStatus.Packet, demuxer.TryReadPacket(out var first));
        Assert.True(first.IsKey);
        Assert.True(first.Timestamp <= target);
        var expectedKey = expected.Packets.Where(packet => packet.IsKey && packet.Timestamp <= target).MaxBy(packet => packet.Timestamp)!;
        Assert.Equal(expectedKey.Timestamp, first.Timestamp, tolerance: 1);

        Assert.True(demuxer.Seek(all[0].Timestamp));
        Assert.Equal(all.Count, ReadAll(demuxer).Count);
    }

    private static byte[][] SplitXiphHeaders(byte[] description)
    {
        var count = description[0] + 1;
        var lengths = new int[count];
        var offset = 1;
        for (var i = 0; i < count - 1; i++)
        {
            int value;
            do
            {
                value = description[offset++];
                lengths[i] += value;
            }
            while (value == 255);
        }

        var headers = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            var length = i == count - 1 ? description.Length - offset : lengths[i];
            headers[i] = description.AsSpan(offset, length).ToArray();
            offset += length;
        }

        return headers;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Demux_TruncatedFile_DoesNotThrow(string name)
    {
        var content = File.ReadAllBytes(FixturePath(name));
        for (var length = 0; length < content.Length; length += 61)
        {
            var demuxer = MediaDemuxer.Create(content.AsMemory(0, length), isComplete: true);
            if (demuxer is not null)
            {
                ReadAll(demuxer);
            }
        }
    }

    [Theory]
    [InlineData(4_000_000u, 0u)]
    [InlineData(4_000_000u, 1u)]
    [InlineData(uint.MaxValue, uint.MaxValue)]
    [InlineData(20u, 100u)]
    public void Demux_TrackRunWithoutSampleSizes_IsIndexedOnceItsBytesAreReceived(uint count, uint size)
    {
        byte[] file =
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
                        .. Box("mdhd", [.. new byte[12], .. UInt32(1000), .. new byte[8]]),
                        .. Box("hdlr", [.. new byte[8], .. "vide"u8, .. new byte[13]]),
                        .. Box("minf", Box("stbl", Box("stsd", [.. UInt32(0), .. UInt32(1), .. Box("avc1", [.. new byte[24], 1, 64, 0, 240, .. new byte[50], .. Box("avcC", [1, 0x42, 0, 0x1E, 0xFF, 0xE0, 0])])]))),
                    ]),
                ]),
                .. Box("mvex", Box("trex", [.. UInt32(0), .. UInt32(1), .. UInt32(1), .. UInt32(40), .. UInt32(size), .. UInt32(0)])),
            ]),
        ];
        var moof = Box("moof", Box("traf", [.. Box("tfhd", [.. UInt32(0x20000), .. UInt32(1)]), .. Box("trun", [.. UInt32(0), .. UInt32(count)])]));
        file = [.. file, .. moof, .. new byte[64]];

        var demuxer = MediaDemuxer.Create(file, isComplete: false);
        Assert.NotNull(demuxer);
        Assert.NotEmpty(demuxer.Tracks);
        Assert.Equal(MediaDemuxerReadStatus.NeedMoreData, demuxer.TryReadPacket(out _));
        Assert.Null(demuxer.Error);
        Assert.Equal(0, demuxer.IndexedPacketCount);

        // The resource never has the bytes of the samples it claims, or has them
        file = [.. file, .. new byte[2000]];
        demuxer.Update(file, isComplete: true);
        Assert.Equal(count == 20 ? 20 : 0, demuxer.IndexedPacketCount);
        Assert.Equal(count == 20 ? MediaDemuxerReadStatus.Packet : MediaDemuxerReadStatus.Error, demuxer.TryReadPacket(out var packet));
        Assert.Equal(count == 20 ? 100 : 0, packet.Data.Length);

    }

    private static byte[] Box(string type, ReadOnlySpan<byte> content) => [.. UInt32((uint)content.Length + 8), .. System.Text.Encoding.ASCII.GetBytes(type), .. content];

    private static byte[] UInt32(uint value)
    {
        var bytes = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>A progressive MP4 file of PCM audio: a movie box that describes the samples, of the same size, then their bytes.</summary>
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
    }

    [Fact]
    public void Demux_SamplesOfTheSameSize_AreIndexedAsTheirBytesAreReceived()
    {
        var samples = new byte[100_000];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)(i * 7);
        }

        var file = CreatePcmMp4(sampleCount: 50_000, sampleSize: 2, samples);
        var headerLength = file.Length - samples.Length;
        var demuxer = MediaDemuxer.Create(file.AsMemory(0, headerLength), isComplete: false);
        Assert.NotNull(demuxer);
        Assert.True(demuxer.HasTracks);
        Assert.Equal(6_250_000, demuxer.Duration);
        Assert.InRange(demuxer.IndexedPacketCount, 1, 4096);

        var packets = new List<MediaDemuxedPacket>();
        for (var length = headerLength + 1001; length < file.Length; length += 1001)
        {
            demuxer.Update(file.AsMemory(0, length), isComplete: false);
            packets.AddRange(ReadAll(demuxer));

            // Every sample received can be read, and the index does not grow much faster than the content
            Assert.Equal((length - headerLength) / 2, packets.Count);
            Assert.InRange(demuxer.IndexedPacketCount, packets.Count, Math.Max(4096, length));
            Assert.Equal(packets.Count * 125, demuxer.GetAvailableEnd(1));
        }

        demuxer.Update(file, isComplete: true);
        packets.AddRange(ReadAll(demuxer));
        Assert.Null(demuxer.Error);
        Assert.Equal(MediaDemuxerReadStatus.EndOfStream, demuxer.TryReadPacket(out _));
        Assert.Equal(samples, packets.SelectMany(packet => packet.Data.ToArray()));
        Assert.Equal(Enumerable.Range(0, 50_000).Select(i => i * 125L), packets.Select(packet => packet.Timestamp));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData((uint)int.MaxValue)]
    public void Demux_SamplesOfTheSameSizeThatTheResourceDoesNotHave_AreNotIndexed(uint sampleSize)
    {
        var file = CreatePcmMp4(sampleCount: 4_190_000, sampleSize, samples: new byte[100]);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var demuxer = MediaDemuxer.Create(file.AsMemory(0, file.Length - 10), isComplete: false);
        Assert.NotNull(demuxer);
        Assert.True(demuxer.HasTracks);
        demuxer.Update(file, isComplete: true);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 5 * 1024 * 1024);
        Assert.InRange(demuxer.IndexedPacketCount, 1, 4096);
        Assert.Equal(sampleSize == 1 ? 100 : 0, ReadAll(demuxer).Count);
        Assert.Equal(MediaDemuxerReadStatus.EndOfStream, demuxer.TryReadPacket(out _));
    }

    [Theory]
    [InlineData("flac.flac")]
    [InlineData("mp3.mp3")]
    public void Demux_ReceivedInSmallChunks_SearchesTheNextFrameOnce(string name)
    {
        // The header of a frame, or the end of the last one, followed by bytes without frame
        var file = File.ReadAllBytes(FixturePath(name));
        var frameStart = name is "flac.flac" ? file.AsSpan().IndexOf(ReadAll(MediaDemuxer.Create(file, isComplete: true)!)[0].Data.Span) + 32 : file.Length;
        byte[] content = [.. file.AsSpan(0, frameStart), .. new byte[512 * 1024]];
        var demuxer = Assert.IsType<AudioStreamDemuxer>(MediaDemuxer.Create(content.AsMemory(0, frameStart), isComplete: false));
        for (var length = frameStart; length < content.Length; length += 256)
        {
            demuxer.Update(content.AsMemory(0, length), isComplete: false);
        }

        demuxer.Update(content, isComplete: true);
        Assert.Null(demuxer.Error);
        Assert.True(demuxer.IsIndexComplete);
        Assert.InRange(demuxer.SearchedLength, 1024, 2 * content.Length);
    }

    [Theory]
    [InlineData(new byte[] { 0x82, 0 }, 1)] // Xiph
    [InlineData(new byte[] { 0x82, 1, 0, 0xFC }, 2)]
    [InlineData(new byte[] { 0x82, 1, 1, 0xFC }, 2)]
    [InlineData(new byte[] { 0x84, 0xFF }, 256)] // Fixed size
    [InlineData(new byte[] { 0x86, 1, 0x80, 0xFC }, 2)] // EBML
    public void Demux_LaceWithAnEmptyFrame_IsAnError(byte[] block, int frameCount)
    {
        var demuxer = MediaDemuxer.Create(CreateWebM([0x80, 0xFC], block), isComplete: true)!;

        // The block before the lace is read, and the lace adds no packet
        var packets = new List<MediaDemuxedPacket>();
        while (demuxer.TryReadPacket(out var packet) is MediaDemuxerReadStatus.Packet)
        {
            packets.Add(packet);
        }

        Assert.NotNull(demuxer.Error);
        Assert.True(packets.Count <= 1, $"{packets.Count} packets are read from a lace of {frameCount} frames");
    }

    [Theory]
    [InlineData(new byte[] { 0x82, 1, 1, 0xFC, 0xFD })]
    [InlineData(new byte[] { 0x84, 1, 0xFC, 0xFD })]
    [InlineData(new byte[] { 0x86, 1, 0x81, 0xFC, 0xFD })]
    public void Demux_Lace_GivesItsFrames(byte[] block)
    {
        var demuxer = MediaDemuxer.Create(CreateWebM(block), isComplete: true)!;

        var packets = ReadAll(demuxer);

        Assert.Null(demuxer.Error);
        Assert.Equal([0xFC, 0xFD], packets.Select(packet => (int)Assert.Single(packet.Data.ToArray())));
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

    [Fact]
    public void Demux_Wav()
    {
        var samples = new byte[10000 * 4];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)i;
        }

        var file = CreateWav(channels: 2, sampleRate: 8000, bitsPerSample: 16, samples);
        var demuxer = MediaDemuxer.Create(file, isComplete: true)!;
        var track = Assert.Single(demuxer.Tracks);
        Assert.Equal("pcm-s16", track.Codec);
        Assert.Equal(8000, track.SampleRate);
        Assert.Equal(2, track.ChannelCount);
        Assert.Equal(1_250_000, demuxer.Duration);

        var packets = ReadAll(demuxer);
        Assert.Equal([0, 512_000, 1_024_000], packets.Select(packet => packet.Timestamp));
        Assert.Equal(samples, packets.SelectMany(packet => packet.Data.ToArray()));
    }

    [Theory]
    [InlineData(new byte[] { 0x00, 0x00, 0x00, 0x08, (byte)'f', (byte)'t', (byte)'y', (byte)'p' }, "mp4")]
    [InlineData(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }, "webm")]
    [InlineData(new byte[] { (byte)'O', (byte)'g', (byte)'g', (byte)'S' }, "ogg")]
    [InlineData(new byte[] { (byte)'f', (byte)'L', (byte)'a', (byte)'C' }, "flac")]
    [InlineData(new byte[] { 1, 2, 3, 4 }, null)]
    public void Sniff(byte[] data, string? expected)
    {
        Assert.Equal(expected, MediaDemuxer.Sniff(data));
    }

    internal static byte[] CreateWav(int channels, int sampleRate, int bitsPerSample, byte[] samples)
    {
        var blockAlign = channels * bitsPerSample / 8;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * blockAlign);
        writer.Write((short)blockAlign);
        writer.Write((short)bitsPerSample);
        writer.Write("data"u8);
        writer.Write(samples.Length);
        writer.Write(samples);
        writer.Flush();
        return stream.ToArray();
    }

    private static List<MediaDemuxedPacket> ReadAll(MediaDemuxer demuxer)
    {
        var result = new List<MediaDemuxedPacket>();
        while (demuxer.TryReadPacket(out var packet) == MediaDemuxerReadStatus.Packet)
        {
            result.Add(packet);
        }

        return result;
    }

    private static void AssertPackets(ExpectedFixture expected, List<MediaDemuxedPacket> actual)
    {
        Assert.Equal(expected.Packets.Count, actual.Count);
        for (var i = 0; i < actual.Count; i++)
        {
            var expectedPacket = expected.Packets[i];
            var actualPacket = actual[i];
            Assert.True(expectedPacket.Data.AsSpan().SequenceEqual(actualPacket.Data.Span), $"Packet {i}: the data differs");
            Assert.True(Math.Abs(expectedPacket.Timestamp - actualPacket.Timestamp) <= 1, $"Packet {i}: expected timestamp {expectedPacket.Timestamp}, actual {actualPacket.Timestamp}");
            Assert.True(expectedPacket.IsKey == actualPacket.IsKey, $"Packet {i}: expected key {expectedPacket.IsKey}");
        }
    }

    internal sealed record ExpectedPacket(long Timestamp, long Duration, bool IsKey, byte[] Data);

    internal sealed class ExpectedFixture
    {
        public required string Codec { get; init; }
        public byte[]? Description { get; init; }
        public int CodedWidth { get; init; }
        public int CodedHeight { get; init; }
        public int SampleRate { get; init; }
        public int NumberOfChannels { get; init; }
        public required List<ExpectedPacket> Packets { get; init; }

        public static ExpectedFixture Load(string name)
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(FixturePath(name + ".json")));
            var root = document.RootElement;
            return new ExpectedFixture
            {
                Codec = root.GetProperty("codec").GetString()!,
                Description = root.GetProperty("description").ValueKind == JsonValueKind.String ? Convert.FromBase64String(root.GetProperty("description").GetString()!) : null,
                CodedWidth = root.TryGetProperty("codedWidth", out var width) ? width.GetInt32() : 0,
                CodedHeight = root.TryGetProperty("codedHeight", out var height) ? height.GetInt32() : 0,
                SampleRate = root.TryGetProperty("sampleRate", out var sampleRate) ? sampleRate.GetInt32() : 0,
                NumberOfChannels = root.TryGetProperty("numberOfChannels", out var channels) ? channels.GetInt32() : 0,
                Packets = [.. root.GetProperty("packets").EnumerateArray().Select(packet => new ExpectedPacket(
                    packet.GetProperty("timestamp").GetInt64(),
                    packet.GetProperty("duration").GetInt64(),
                    packet.GetProperty("key").GetBoolean(),
                    Convert.FromBase64String(packet.GetProperty("data").GetString()!)))],
            };
        }
    }
}
