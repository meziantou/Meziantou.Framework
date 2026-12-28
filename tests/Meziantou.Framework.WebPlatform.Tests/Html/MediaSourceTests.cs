using System.Globalization;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.Media.Containers;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>
/// The Media Source Extensions (https://w3c.github.io/media-source/) with a fake media backend whose byte stream format is
/// made of lines: <c>init duration=4 a=1 v=2:320x240</c> is an initialization segment (an audio track 1 and a video track 2),
/// and <c>media 1:0:1:k 2:0.5:0.5</c> is a media segment (track:timestamp:duration, <c>k</c> for a key frame; the audio
/// frames are always key frames). For Encrypted Media Extensions, <c>keyids=0101...</c> adds a <c>keyids</c>
/// Initialization Data to an initialization segment, and <c>e=0101...</c> encrypts a frame with the key ID (<c>e=0101...!</c>
/// gives it subsamples that do not match its data).
/// </summary>
public sealed class MediaSourceTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private const string Prelude = """
        <video></video>
        <script>
        const log = [];
        const video = document.querySelector('video');
        const source = new MediaSource();
        const encode = text => new TextEncoder().encode(text);
        const ranges = r => { let s = ''; for (let i = 0; i < r.length; i++) s += '[' + r.start(i) + ',' + r.end(i) + ')'; return s; };
        const event = (target, type) => new Promise(resolve => target.addEventListener(type, resolve, { once: true }));
        const append = (buffer, text) => { buffer.appendBuffer(encode(text)); return event(buffer, 'updateend'); };
        const open = () => { video.src = URL.createObjectURL(source); return event(source, 'sourceopen'); };
        for (const type of ['loadedmetadata', 'loadeddata', 'canplay', 'canplaythrough', 'waiting', 'playing', 'seeking', 'seeked', 'ended', 'error', 'durationchange', 'emptied'])
          video.addEventListener(type, () => log.push(type));
        const done = () => document.title = log.join('|');
        </script>
        """;

    private Document Load(string script, MediaBackend? backend = null, WebPlatformFeatures? features = null, bool prelude = true, string url = "https://example.com/", MediaKeysStorageBackend? mediaKeysStorage = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            MediaBackend = backend ?? new FakeBackend(),
            MediaKeysStorage = mediaKeysStorage,
            TimeProvider = _clock,
            Features = features ?? WebPlatformFeatures.Default,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });
        var document = context.Navigate(url, _ => (prelude ? Prelude : "") + "<script>(async () => {" + script + "})().catch(e => document.title = 'FAILED: ' + e);</script>");
        Advance(0.01);
        Assert.True(_errors.Count == 0, string.Join("\n", _errors.Select(error => error.Message)));
        return document;
    }

    /// <summary>Runs the tasks and the timers of the event loop for a duration of the fake clock.</summary>
    private void Advance(double seconds)
    {
        var eventLoop = _contexts.EventLoop;
        var remaining = TimeSpan.FromSeconds(seconds);
        while (remaining > TimeSpan.Zero)
        {
            eventLoop.RunUntilIdle();
            var next = eventLoop.PromoteDueTimers();
            if (next is null || next.Value > remaining)
                break;

            if (next.Value > TimeSpan.Zero)
            {
                _clock.Advance(next.Value);
                remaining -= next.Value;
            }
        }

        if (remaining > TimeSpan.Zero)
        {
            _clock.Advance(remaining);
        }

        eventLoop.PromoteDueTimers();
        eventLoop.RunUntilIdle();
    }

    [Fact]
    public void ObjectUrl_IsNotResolvedByAnotherOrigin()
    {
        // The frame is sandboxed: its origin is opaque, and the URL of the media source of its parent is not resolved
        var document = Load("""
            const url = URL.createObjectURL(source);
            source.addEventListener('sourceopen', () => log.push('sourceopen'));
            window.onmessage = e => { log.push(e.data, source.readyState); done(); };
            const frame = document.createElement('iframe');
            frame.sandbox = 'allow-scripts';
            frame.srcdoc = '<video src="' + url + '" onerror="parent.postMessage(\'error \' + this.error.code, \'*\')"></video>';
            document.body.append(frame);
            """);

        Assert.Equal("error 4|closed", document.Title);
    }

    [Fact]
    public void IsTypeSupported_AsksTheBackend()
    {
        var document = Load("""
            log.push(MediaSource.isTypeSupported('video/fake; codecs="f1"'), MediaSource.isTypeSupported('video/fake'), MediaSource.isTypeSupported('video/other; codecs="f1"'), MediaSource.isTypeSupported(''));
            await open();
            try { source.addSourceBuffer('video/other'); } catch (e) { log.push(e.name); }
            try { source.addSourceBuffer(''); } catch (e) { log.push(e.name); }

            // A type without codecs is accepted by addSourceBuffer()
            source.addSourceBuffer('video/fake');
            log.push(source.sourceBuffers.length);
            done();
            """);

        // As in the browsers, a type without codecs may be supported
        Assert.Equal("true|true|false|false|NotSupportedError|TypeError|1", document.Title);
    }

    [Fact]
    public void MetadataBackend_ParsesTheWebMByteStream()
    {
        var file = string.Join(',', MediaElementTests.TestMediaFiles.Create("webm-sized-clusters"));
        var document = Load($$"""
            log.push(MediaSource.isTypeSupported('video/webm; codecs="vp8, opus"'), MediaSource.isTypeSupported('video/webm; codecs="theora"'), MediaSource.isTypeSupported('audio/mpeg'));
            await open();
            const buffer = source.addSourceBuffer('video/webm; codecs="vp8, opus"');
            await append2(buffer, new Uint8Array([{{file}}]));
            log.push('rs=' + video.readyState, video.videoWidth + 'x' + video.videoHeight, 'tracks=' + video.audioTracks.length + '/' + video.videoTracks.length, 'buffered=' + ranges(buffer.buffered));
            done();
            function append2(buffer, data) { buffer.appendBuffer(data); return event(buffer, 'updateend'); }
            """, MetadataMediaBackend.Instance);

        // Each cluster has one video frame: the duration of the last frame of a cluster is estimated
        Assert.Equal("true|false|true|durationchange|loadedmetadata|rs=1|64x48|tracks=1/1|buffered=[0,0.033)[1,1.033)", document.Title);
    }

    [Fact]
    public void MetadataBackend_LimitsTheFramesOfAnMp4MediaSegment()
    {
        using var parser = MetadataMediaBackend.Instance.CreateSegmentParser("video/mp4", [])!;

        // The initialization segment: an H.264 track 1 (timescale 1000) whose samples last 1 ms by default
        byte[] visualEntry = [0, 0, 0, 0, 0, 0, 0, 1, .. new byte[16], 0, 64, 0, 48, 0, 0x48, 0, 0, 0, 0x48, 0, 0, 0, 0, 0, 0, 0, 1, .. new byte[32], 0, 0x18, 0xFF, 0xFF];
        var trak = Box("trak"u8, [
            .. FullBox("tkhd"u8, 3, [.. new byte[8], 0, 0, 0, 1, .. new byte[60], 0, 64, 0, 0, 0, 48, 0, 0]),
            .. Box("mdia"u8, [
                .. FullBox("mdhd"u8, 0, [.. new byte[8], 0, 0, 0x03, 0xE8, 0, 0, 0, 0, 0x55, 0xC4, 0, 0]),
                .. FullBox("hdlr"u8, 0, [0, 0, 0, 0, .. "vide"u8, .. new byte[13]]),
                .. Box("minf"u8, Box("stbl"u8, FullBox("stsd"u8, 0, [0, 0, 0, 1, .. Box("avc1"u8, [.. visualEntry, .. Box("avcC"u8, [1, 0x42, 0xC0, 0x1E, 0xFF, 0xE0, 0])])]))),
            ]),
        ]);
        var mvhd = FullBox("mvhd"u8, 0, [.. new byte[8], 0, 0, 0x03, 0xE8, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, .. new byte[70], 0, 0, 0, 2]);
        var mvex = Box("mvex"u8, FullBox("trex"u8, 0, [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0]));
        var moov = Box("moov"u8, [.. mvhd, .. trak, .. mvex]);
        var initialization = parser.Parse(moov);
        Assert.Equal(MediaSegmentParseStatus.InitializationSegment, initialization.Status);

        // Media segments whose trun boxes have no sample records and the largest sample count: a sample has at least one byte,
        // so a segment of a few bytes has a few frames
        var trun = FullBox("trun"u8, 0, [0xFF, 0xFF, 0xFF, 0xFF]);
        var traf = Box("traf"u8, [.. FullBox("tfhd"u8, 0x020000, [0, 0, 0, 1]), .. trun, .. trun]);
        foreach (var dataLength in (int[])[0, 1000, 2 * MediaContainer.MaxSamples])
        {
            byte[] segment = [.. Box("moof"u8, [.. FullBox("mfhd"u8, 0, [0, 0, 0, 1]), .. traf, .. traf]), .. Box("mdat"u8, new byte[dataLength])];
            var media = parser.Parse(segment);
            Assert.Equal(MediaSegmentParseStatus.MediaSegment, media.Status);
            Assert.Equal(Math.Min(MediaContainer.MaxSamples, segment.Length), media.Frames.Count);
        }

        static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

        static byte[] Box(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload) => [.. BigEndian(8 + payload.Length), .. type, .. payload];

        static byte[] FullBox(ReadOnlySpan<byte> type, int versionAndFlags, ReadOnlySpan<byte> payload) => Box(type, [.. BigEndian(versionAndFlags), .. payload]);
    }

    [Fact(DisableParallelization = true)]
    public void MediaContainer_SegmentIndexes_ReadOnlyTheReferencesOfTheBox()
    {
        // Each segment index declares 65,535 references and has none: the references outside of the box are not read
        byte[] sidx = [0, 0, 0, 32, .. "sidx"u8, .. new byte[4], 0, 0, 0, 1, 0, 0, 0x03, 0xE8, .. new byte[10], 0xFF, 0xFF];
        var data = new byte[sidx.Length * 50_000];
        for (var offset = 0; offset < data.Length; offset += sidx.Length)
        {
            sidx.CopyTo(data, offset);
        }

        var container = CpuTimeBudget.Run("Reading many segment indexes", TimeSpan.FromSeconds(1), () =>
        {
            MediaContainer.Parse(data);
            return MediaContainer.SniffContainer(data);
        });
        Assert.Equal("mp4", container);
    }

    [Fact(DisableParallelization = true)]
    public void MediaContainer_SizesInSamples_ChunksWithTheSameData_AreReadOnce()
    {
        // The chunks of an H.264 track have one sample each, at the same offset: 63 empty units, then a sequence parameter set
        byte[] sps = [0x67, 0x42, 0xC0, 0x1E, 0xDA, 0x02, 0x80, 0xF6, 0x80, 0x6D, 0x0A, 0x13, 0x50];
        byte[] sample = [.. Enumerable.Repeat<byte[]>([0, 0, 0, 1, 0x09], 63).SelectMany(unit => unit), .. BigEndian(sps.Length), .. sps];
        const int ChunkCount = MediaContainer.MaxSamples;
        var chunkOffsets = new byte[ChunkCount * 4];
        var ftyp = Box("ftyp"u8, [.. "isom"u8, 0, 0, 2, 0]);
        var offset = BigEndian(ftyp.Length + 8);
        for (var i = 0; i < chunkOffsets.Length; i += 4)
        {
            offset.CopyTo(chunkOffsets, i);
        }

        byte[] visualEntry = [0, 0, 0, 0, 0, 0, 0, 1, .. new byte[16], 0, 64, 0, 48, 0, 0x48, 0, 0, 0, 0x48, 0, 0, 0, 0, 0, 0, 0, 1, .. new byte[32], 0, 0x18, 0xFF, 0xFF];
        var stbl = Box("stbl"u8, [
            .. FullBox("stsd"u8, 0, [0, 0, 0, 1, .. Box("avc1"u8, [.. visualEntry, .. Box("avcC"u8, [1, 0x42, 0xC0, 0x1E, 0xFF, 0xE0, 0])])]),
            .. FullBox("stts"u8, 0, [0, 0, 0, 1, .. BigEndian(ChunkCount), 0, 0, 0, 1]),
            .. FullBox("stsc"u8, 0, [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1]),
            .. FullBox("stsz"u8, 0, [.. BigEndian(sample.Length), .. BigEndian(ChunkCount)]),
            .. FullBox("stco"u8, 0, [.. BigEndian(ChunkCount), .. chunkOffsets]),
        ]);
        var trak = Box("trak"u8, [
            .. FullBox("tkhd"u8, 3, [.. new byte[8], 0, 0, 0, 1, .. new byte[60], 0, 64, 0, 0, 0, 48, 0, 0]),
            .. Box("mdia"u8, [
                .. FullBox("mdhd"u8, 0, [.. new byte[8], 0, 0, 0x03, 0xE8, 0, 0, 0, 0, 0x55, 0xC4, 0, 0]),
                .. FullBox("hdlr"u8, 0, [0, 0, 0, 0, .. "vide"u8, .. new byte[13]]),
                .. Box("minf"u8, stbl),
            ]),
        ]);
        var mvhd = FullBox("mvhd"u8, 0, [.. new byte[8], 0, 0, 0x03, 0xE8, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, .. new byte[70], 0, 0, 0, 2]);
        byte[] data = [.. ftyp, .. Box("mdat"u8, sample), .. Box("moov"u8, [.. mvhd, .. trak])];

        var info = CpuTimeBudget.Run("Reading the sizes of the samples", TimeSpan.FromSeconds(0.8), () => MediaContainer.Parse(data));
        Assert.NotNull(info);
        Assert.Equal((64, 48), Assert.Single(info.VideoSizes) is var size ? (size.Width, size.Height) : default);

        static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

        static byte[] Box(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload) => [.. BigEndian(8 + payload.Length), .. type, .. payload];

        static byte[] FullBox(ReadOnlySpan<byte> type, int versionAndFlags, ReadOnlySpan<byte> payload) => Box(type, [.. BigEndian(versionAndFlags), .. payload]);
    }

    [Fact(DisableParallelization = true)]
    public void MediaContainer_SizesInSamples_AreSearchedInABudgetSharedByTheTracks()
    {
        // 64 H.264 tracks whose single chunk has the largest number of samples of one byte: the samples after the end of the
        // file are not read, and the samples read by all the tracks are limited
        byte[] visualEntry = [0, 0, 0, 0, 0, 0, 0, 1, .. new byte[16], 0, 64, 0, 48, 0, 0x48, 0, 0, 0, 0x48, 0, 0, 0, 0, 0, 0, 0, 1, .. new byte[32], 0, 0x18, 0xFF, 0xFF];
        var stbl = Box("stbl"u8, [
            .. FullBox("stsd"u8, 0, [0, 0, 0, 1, .. Box("avc1"u8, [.. visualEntry, .. Box("avcC"u8, [1, 0x42, 0xC0, 0x1E, 0xFF, 0xE0, 0])])]),
            .. FullBox("stts"u8, 0, [0, 0, 0, 1, 0x7F, 0xFF, 0xFF, 0xFF, 0, 0, 0, 1]),
            .. FullBox("stsc"u8, 0, [0, 0, 0, 1, 0, 0, 0, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 1]),
            .. FullBox("stsz"u8, 0, [0, 0, 0, 1, 0x7F, 0xFF, 0xFF, 0xFF]),
            .. FullBox("stco"u8, 0, [0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0]),
        ]);
        var trak = Box("trak"u8, [
            .. FullBox("tkhd"u8, 3, [.. new byte[8], 0, 0, 0, 1, .. new byte[60], 0, 64, 0, 0, 0, 48, 0, 0]),
            .. Box("mdia"u8, [
                .. FullBox("mdhd"u8, 0, [.. new byte[8], 0, 0, 0x03, 0xE8, 0, 0, 0, 0, 0x55, 0xC4, 0, 0]),
                .. FullBox("hdlr"u8, 0, [0, 0, 0, 0, .. "vide"u8, .. new byte[13]]),
                .. Box("minf"u8, stbl),
            ]),
        ]);
        var mvhd = FullBox("mvhd"u8, 0, [.. new byte[8], 0, 0, 0x03, 0xE8, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, .. new byte[70], 0, 0, 0, 2]);
        byte[] data = [.. Box("moov"u8, [.. mvhd, .. Enumerable.Range(0, MediaContainer.MaxTracks).SelectMany(_ => trak)]), .. Box("mdat"u8, new byte[1024 * 1024])];

        var info = CpuTimeBudget.Run("Reading the sample sizes of many tracks", TimeSpan.FromSeconds(1), () => MediaContainer.Parse(data));
        Assert.NotNull(info);
        Assert.Equal(MediaContainer.MaxTracks, info.Tracks.Count);

        static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

        static byte[] Box(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload) => [.. BigEndian(8 + payload.Length), .. type, .. payload];

        static byte[] FullBox(ReadOnlySpan<byte> type, int versionAndFlags, ReadOnlySpan<byte> payload) => Box(type, [.. BigEndian(versionAndFlags), .. payload]);
    }

    [Fact]
    public void WithoutSegmentParser_NoTypeIsSupported()
    {
        var document = Load("log.push(MediaSource.isTypeSupported('video/fake; codecs=\"f1\"')); done();", new BackendWithoutMediaSource());
        Assert.Equal("false", document.Title);
    }

    [Fact]
    public void Attach_OpensTheSourceAndTheSegmentsSetTheReadyState()
    {
        var document = Load("""
            log.push(source.readyState, String(source.duration));
            await open();
            log.push(source.readyState, video.readyState, video.networkState);
            const buffer = source.addSourceBuffer('video/fake; codecs="f1"');
            await append(buffer, 'init duration=4 a=1 v=2:320x240\n');
            log.push('rs=' + video.readyState, 'd=' + video.duration, video.videoWidth + 'x' + video.videoHeight, 'tracks=' + video.audioTracks.length + '/' + video.videoTracks.length, 'active=' + source.activeSourceBuffers.length);
            log.push(buffer.audioTracks[0] === video.audioTracks[0], video.videoTracks[0].sourceBuffer === buffer, video.videoTracks[0].selected);
            await append(buffer, 'media 1:0:1 2:0:1:k 1:1:1 2:1:1\n');
            log.push('buffered=' + ranges(buffer.buffered), 'element=' + ranges(video.buffered), 'seekable=' + ranges(video.seekable));
            await event(video, 'canplaythrough');
            log.push('rs=' + video.readyState);
            done();
            """);

        Assert.Equal("closed|NaN|open|0|2|durationchange|loadedmetadata|rs=1|d=4|320x240|tracks=1/1|active=1|true|true|true|buffered=[0,2)|element=[0,2)|seekable=[0,4)|loadeddata|canplay|canplaythrough|rs=4", document.Title);
    }

    [Fact]
    public void Playback_StopsAtTheEndOfTheBufferedDataAndResumesWhenDataIsAppended()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('video/fake; codecs="f1"');
            await append(buffer, 'init duration=4 v=1:10x10\nmedia 1:0:1:k\n');
            video.play();
            await event(video, 'playing');
            await event(video, 'waiting');
            log.length = 0;
            log.push('t=' + video.currentTime, 'rs=' + video.readyState);
            await append(buffer, 'media 1:1:1:k 1:2:1 1:3:1\n');
            source.endOfStream();
            await event(video, 'ended');
            log.push('t=' + video.currentTime, source.readyState);
            done();
            """);

        Advance(1.5);
        Assert.Equal("", document.Title);
        Advance(5);
        Assert.Equal("t=1|rs=2|canplay|playing|canplaythrough|ended|t=4|ended", document.Title);
    }

    [Fact]
    public void Seek_WaitsForTheDataOfTheNewPosition()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('video/fake; codecs="f1"');
            await append(buffer, 'init duration=10 v=1:10x10\nmedia 1:0:1:k\n');
            await event(video, 'canplaythrough');
            log.length = 0;
            video.currentTime = 5;
            log.push(video.seeking, video.readyState);
            await append(buffer, 'media 1:5:1:k\n');
            log.push(video.seeking);
            await event(video, 'seeked');
            log.push(video.currentTime, ranges(video.buffered));
            done();
            """);

        // The seek completes in a task once the data of the new position is appended
        Assert.Equal("true|1|seeking|false|seeked|5|[0,1)[5,6)", document.Title);
    }

    [Fact]
    public void CodedFrameProcessing_AppliesTheTimestampOffsetTheAppendWindowAndTheMode()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('video/fake; codecs="f1"');
            buffer.timestampOffset = 10;
            buffer.appendWindowStart = 11;
            buffer.appendWindowEnd = 13;
            await append(buffer, 'init a=1\nmedia 1:0:1 1:1:1 1:2:1 1:3:1\n');
            log.push(ranges(buffer.buffered), source.duration);

            // In the sequence mode, the next segment follows the previous one whatever its timestamps
            buffer.abort();
            buffer.mode = 'sequence';
            await append(buffer, 'media 1:100:1 1:101:1\n');
            log.push(ranges(buffer.buffered), buffer.timestampOffset);
            done();
            """);

        Assert.Equal("[11,13)|Infinity|[11,15)|-87", WithoutMediaEvents(document.Title));
    }

    [Fact]
    public void Remove_RemovesTheFramesUpToTheNextKeyFrame()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('video/fake; codecs="f1"');
            await append(buffer, 'init duration=8 v=1:10x10\nmedia 1:0:1:k 1:1:1 1:2:1 1:3:1 1:4:1:k 1:5:1 1:6:1:k 1:7:1\n');
            try { buffer.remove(-1, 2); } catch (e) { log.push(e.name); }
            buffer.remove(1, 3);
            log.push(buffer.updating);
            await event(buffer, 'updateend');
            log.push(ranges(buffer.buffered));
            try { source.duration = 3; } catch (e) { log.push(e.name); }
            buffer.remove(1, Infinity);
            await event(buffer, 'updateend');
            source.duration = 0.5;
            log.push(ranges(buffer.buffered), source.duration, video.duration);
            done();
            """);

        // The frames of the group of pictures that follow the removed frames are removed too; the duration cannot be less than the buffered frames
        Assert.Equal("TypeError|true|[0,1)[4,8)|InvalidStateError|[0,1)|1|1", WithoutMediaEvents(document.Title));
    }

    [Fact]
    public void TrackBuffer_IsEquivalentToAList()
    {
#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
        var random = new Random(42);
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var buffer = new TrackBuffer(1, isVideo: true);
            var model = new TrackBufferModel();
            var timeRange = random.Next(5, 2000);
            for (var step = 0; step < 300; step++)
            {
                double time = random.Next(timeRange);
                switch (random.Next(20))
                {
                    case < 13:
                    {
                        // Usually appended in decode order, sometimes with a reordered presentation or the timestamps of other frames
                        var decodeTimestamp = random.Next(8) == 0 || model.Frames.Count == 0 ? time : model.Frames[^1].DecodeTimestamp + random.Next(3);
                        var presentationTimestamp = random.Next(4) == 0 ? time : decodeTimestamp + random.Next(3);
                        var width = random.Next(10) == 0 ? 20 : 10;
                        var frame = new BufferedFrame(presentationTimestamp, decodeTimestamp, random.Next(1, 4) * 0.75, random.Next(6) == 0, width, width, random.Next(1, 100));
                        buffer.Add(frame);
                        model.Add(frame);
                        break;
                    }

                    case < 17:
                    {
                        var end = random.Next(10) == 0 ? double.PositiveInfinity : time + random.Next(20);
                        buffer.LastDecodeTimestamp = model.Frames.Count == 0 || random.Next(2) == 0 ? null : model.Frames[random.Next(model.Frames.Count)].DecodeTimestamp;
                        var expected = model.RemoveRange(time, end, buffer.LastDecodeTimestamp, out var expectedTimestamp);
                        Assert.Equal(expected, buffer.RemoveRange(time, end, out var timestamp));
                        Assert.Equal(expectedTimestamp, timestamp);
                        break;
                    }

                    default:
                    {
                        var expected = model.FindFrameAt(time);
                        Assert.Equal(expected >= 0, buffer.TryFindFrameAt(time, out var frame));
                        if (expected < 0)
                            break;

                        Assert.Equal(model.Frames[expected], frame with { Sequence = 0 });
                        if (random.Next(2) == 0)
                        {
                            buffer.Remove(frame);
                            model.Frames.RemoveAt(expected);
                        }
                        else
                        {
                            buffer.SetDuration(frame, 0.25);
                            model.Frames[expected] = model.Frames[expected] with { Duration = 0.25 };
                        }

                        break;
                    }
                }

                Assert.Equal(model.Frames.Sum(frame => frame.ByteCount), buffer.ByteCount);
                Assert.Equal(model.Frames.Count == 0 ? null : model.Frames.Max(frame => frame.PresentationTimestamp), buffer.HighestPresentationTimestamp);
                Assert.Equal(model.GetRanges(), buffer.Ranges.ToArray());
                Assert.Equal(model.GetVideoSizes(), buffer.VideoSizes);
                Assert.Equal(model.Frames.Where(frame => frame.IsRandomAccessPoint && frame.PresentationTimestamp >= time).Select(frame => (double?)frame.PresentationTimestamp).Min(), buffer.FindRandomAccessPointAtOrAfter(time));
                Assert.Equal(model.Frames.Where(frame => frame.IsRandomAccessPoint && frame.PresentationTimestamp <= time).Select(frame => (double?)frame.PresentationTimestamp).LastOrDefault(), buffer.FindRandomAccessPointAtOrBefore(time));
            }
        }
#pragma warning restore CA5394
    }

    /// <summary>The operations of <see cref="TrackBuffer"/> on a list of frames in decode order.</summary>
    private sealed class TrackBufferModel
    {
        private double _maxFrameDuration;

        public List<BufferedFrame> Frames { get; } = [];

        public void Add(BufferedFrame frame)
        {
            _maxFrameDuration = Math.Max(_maxFrameDuration, frame.Duration);
            var index = Frames.FindIndex(other => other.DecodeTimestamp > frame.DecodeTimestamp);
            Frames.Insert(index < 0 ? Frames.Count : index, frame);
        }

        public int FindFrameAt(double time)
        {
            var result = -1;
            for (var i = 0; i < Frames.Count; i++)
            {
                if (Frames[i].PresentationTimestamp <= time && time < Frames[i].EndTimestamp && (result < 0 || Frames[i].PresentationTimestamp > Frames[result].PresentationTimestamp))
                {
                    result = i;
                }
            }

            return result;
        }

        public bool RemoveRange(double start, double end, double? lastDecodeTimestamp, out double? lastDecodedFrameTimestamp)
        {
            lastDecodedFrameTimestamp = null;
            var kept = new List<BufferedFrame>();
            var removing = false;
            foreach (var frame in Frames)
            {
                var isInRange = frame.PresentationTimestamp >= start && frame.PresentationTimestamp < end;
                removing = isInRange || (removing && !frame.IsRandomAccessPoint);
                if (!removing)
                {
                    kept.Add(frame);
                }
                else if (frame.DecodeTimestamp == lastDecodeTimestamp)
                {
                    lastDecodedFrameTimestamp = frame.PresentationTimestamp;
                }
            }

            var removed = kept.Count != Frames.Count;
            Frames.Clear();
            Frames.AddRange(kept);
            return removed;
        }

        public MediaTimeRange[] GetRanges()
        {
            var result = new List<MediaTimeRange>();
            foreach (var frame in Frames.OrderBy(frame => frame.PresentationTimestamp))
            {
                if (result.Count > 0 && frame.PresentationTimestamp - result[^1].End < _maxFrameDuration)
                {
                    result[^1] = new MediaTimeRange(result[^1].Start, Math.Max(result[^1].End, frame.EndTimestamp));
                }
                else
                {
                    result.Add(new MediaTimeRange(frame.PresentationTimestamp, frame.EndTimestamp));
                }
            }

            return [.. result];
        }

        public (double Time, int Width, int Height)[] GetVideoSizes()
        {
            var result = new List<(double Time, int Width, int Height)>();
            foreach (var frame in Frames)
            {
                if (result.Count == 0 || result[^1].Width != frame.Width)
                {
                    result.Add((frame.PresentationTimestamp, frame.Width, frame.Height));
                }
            }

            return [.. result];
        }
    }

    [Fact]
    public void TrackBuffer_ManyVideoSizes_AreNotCopiedForEachFrame()
    {
        const int FrameCount = 20_000;
        var buffer = new TrackBuffer(1, isVideo: true);
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < FrameCount; i++)
        {
            var size = i % 2 == 0 ? 16 : 32;
            buffer.Add(new BufferedFrame(i, i, 1, IsRandomAccessPoint: true, size, size, 64));
        }

        // A copy of the previous sizes for each frame allocates 3 GB
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocatedBytes, 0, 100_000_000);
        Assert.Equal(FrameCount, buffer.VideoSizes.Length);
        Assert.Same(buffer.VideoSizes, buffer.VideoSizes);
        Assert.Equal((FrameCount - 1, 32, 32), buffer.VideoSizes[^1]);
    }

    [Fact]
    public void AppendBuffer_LimitsTheFramesOfAnAppend()
    {
        // The frames of an append are limited, whatever the number of its segments (each ADTS frame is one)
        const string Script = """
            await open();
            const buffer = source.addSourceBuffer('audio/aac');
            const data = new Uint8Array(FRAME_COUNT * 7);
            for (let i = 0; i < data.length; i += 7) data.set([0xFF, 0xF1, 0x50, 0x80, 0, 0xFF & (7 << 5), 0xFC], i);
            buffer.onerror = () => log.push('buffer error');
            buffer.appendBuffer(data);
            await event(buffer, 'updateend');
            log.push(source.readyState);
            done();
            """;
        var document = Load(Script.Replace("FRAME_COUNT", (SourceBuffer.MaxAppendedFrames + 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), MetadataMediaBackend.Instance);
        Assert.Equal("buffer error|ended", WithoutMediaEvents(document.Title));
    }

    [Fact]
    public void AppendBuffer_ManyFramesWithoutSegment_TakesALinearTime()
    {
        // Each ADTS frame is a media segment for the parser: with a cost by frame that depends on the appended bytes or on the
        // buffered frames, these frames take minutes
        const int FrameCount = 400_000;
        var document = CpuTimeBudget.Run("Appending the frames", TimeSpan.FromSeconds(20), () => Load($$"""
            await open();
            const buffer = source.addSourceBuffer('audio/aac');
            const data = new Uint8Array({{FrameCount}} * 7);
            for (let i = 0; i < data.length; i += 7) data.set([0xFF, 0xF1, 0x50, 0x80, 0, 0xFF & (7 << 5), 0xFC], i);
            buffer.appendBuffer(data);
            await event(buffer, 'updateend');
            log.push(buffer.buffered.length, Math.round(buffer.buffered.end(0)));
            done();
            """, MetadataMediaBackend.Instance));

        Assert.Equal("1|" + Math.Round(FrameCount * 1024 / 44100d, MidpointRounding.ToEven), WithoutMediaEvents(document.Title));
    }

    [Theory(DisableParallelization = true)]
    // Each segment extends the duration
    [InlineData(60_000, "", "init duration=0 v=1:10x10\\n", "media 1:${i * 2}:1:k\\n")]
    // An initialization segment before each media segment
    [InlineData(60_000, "", "init duration=1000000 v=1:10x10\\n", "init v=1:10x10\\nmedia 1:${i * 2}:1:k\\n")]
    // Each frame waits for a key that the session does not have
    [InlineData(60_000, "video.setMediaKeys(await (await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [configuration])).createMediaKeys())", "init duration=1000000 v=1:10x10\\n", "media 1:${i * 2}:1:k:e=01010101010101010101010101010101\\n")]
    public void AppendBuffer_ManySegments_UpdatesTheStateOnce(int segmentCount, string setup, string init, string segment)
    {
        var document = CpuTimeBudget.Run("Appending the segments", TimeSpan.FromSeconds(20), () => Load(EncryptedMediaPrelude + $$"""
            await open();
            await {{(setup.Length == 0 ? "null" : setup)}};
            const buffer = source.addSourceBuffer('video/mp4; codecs="avc1.4d401e"');
            let data = '{{init}}';
            for (let i = 0; i < {{segmentCount}}; i++) data += `{{segment}}`;
            await append(buffer, data);
            log.push(buffer.buffered.length, buffer.buffered.end(buffer.buffered.length - 1));
            done();
            """, new FakeBackend { DefaultCapacity = true }));

        Assert.Equal($"{segmentCount}|{(segmentCount * 2) - 1}", WithoutMediaEvents(document.Title));
    }

    [Fact]
    public void AppendBuffer_SegmentsAfterTheDuration_FireOneDurationChange()
    {
        var document = Load(EncryptedMediaPrelude + """
            await open();
            const buffer = source.addSourceBuffer('video/mp4; codecs="avc1.4d401e"');
            await append(buffer, 'init duration=1 v=1:10x10\nmedia 1:0:1:k\n');
            let durations = [];
            video.addEventListener('durationchange', () => durations.push(video.duration));
            await append(buffer, 'media 1:1:1:k\nmedia 1:2:1:k\nmedia 1:3:1:k\n');
            await new Promise(resolve => setTimeout(resolve));
            log.push('durations=' + durations, source.duration);

            // The segments before an invalid one are buffered, and their frames are decrypted
            const keys = await (await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [configuration])).createMediaKeys();
            const session = keys.createSession();
            session.generateRequest('keyids', keyIdsInitData);
            await event(session, 'message');
            await session.update(license());
            await video.setMediaKeys(keys);
            durations = [];
            video.onwaitingforkey = () => log.push('waitingforkey');
            const error = event(video, 'error');
            await append(buffer, 'media 1:4:1:k:e=01010101010101010101010101010101\nmedia 1:5:1:k:e=01010101010101010101010101010101\ninvalid\n');
            await error;
            log.push('durations=' + durations, source.duration, ranges(buffer.buffered));
            done();
            """);

        Assert.Equal("durations=4|4|error|durations=6|6|[0,6)", WithoutMediaEvents(document.Title));
    }

    [Fact]
    public void AppendBuffer_FramePresentedFarFromItsDecodeTime_TakesALinearTime()
    {
        // The first frame is decoded at 2000000 s and presented at 0: the search of the frames of a presentation time does not
        // read the frames that are decoded in between
        const int FrameCount = 1_000_000;
        var document = CpuTimeBudget.Run("Appending the frames", TimeSpan.FromSeconds(20), () => Load($$"""
            const u16 = n => [(n >> 8) & 255, n & 255];
            const u32 = n => [(n >>> 24) & 255, (n >>> 16) & 255, (n >>> 8) & 255, n & 255];
            const zeros = n => new Array(n).fill(0);
            const box = (type, ...content) => { const bytes = content.flat(); return [...u32(bytes.length + 8), ...[...type].map(c => c.charCodeAt(0)), ...bytes]; };
            const avc1 = box('avc1', zeros(6), u16(1), zeros(16), u16(320), u16(240), u32(0x480000), u32(0x480000), u32(0), u16(1), zeros(32), u16(24), u16(0xffff), box('avcC', [1, 0x42, 0, 0x1e, 0xff, 0xe0, 0]));
            const stbl = box('stbl', box('stsd', u32(0), u32(1), avc1), box('stts', zeros(8)), box('stsc', zeros(8)), box('stsz', zeros(12)), box('stco', zeros(8)));
            const mdia = box('mdia', box('mdhd', u32(0), zeros(8), u32(1000), u32(0), u16(0x55c4), u16(0)), box('hdlr', u32(0), u32(0), [0x76, 0x69, 0x64, 0x65], zeros(12), [0]), box('minf', stbl));
            const tkhd = box('tkhd', u32(7), zeros(8), u32(1), zeros(60), u32(320 << 16), u32(240 << 16));
            const trex = box('trex', u32(0), u32(1), u32(1), u32(1), u32(1), u32(0));
            const init = [...box('ftyp', [0x69, 0x73, 0x6f, 0x35], u32(0)), ...box('moov', box('mvhd', u32(0), zeros(8), u32(1000), u32(0), zeros(80)), box('trak', tkhd, mdia), box('mvex', trex))];
            const base = 2000000000;
            const runs = [box('trun', u32(0x01000800), u32(1), u32(-base | 0)), box('trun', u32(0x01000000), u32({{FrameCount}}))];
            const moof = box('moof', box('mfhd', u32(0), u32(1)), box('traf', box('tfhd', u32(0x20000), u32(1)), box('tfdt', u32(0), u32(base)), ...runs));
            const mdat = new Uint8Array(8 + {{FrameCount}} + 1);
            mdat.set([...u32(mdat.length), 0x6d, 0x64, 0x61, 0x74]);

            await open();
            const buffer = source.addSourceBuffer('video/mp4; codecs="avc1.42001e"');
            const data = new Uint8Array(init.length + moof.length + mdat.length);
            data.set([...init, ...moof]);
            data.set(mdat, init.length + moof.length);
            buffer.appendBuffer(data);
            await event(buffer, 'updateend');
            log.push(ranges(buffer.buffered));
            done();
            """, MetadataMediaBackend.Instance));

        Assert.Equal("[0,0.001)[2000000.001,2001000.001)", WithoutMediaEvents(document.Title));
    }

    /// <summary>Removes the events of the media element from the log (their tasks are interleaved with the ones of the script).</summary>
    private static string WithoutMediaEvents(string title)
    {
        string[] events = ["durationchange", "loadedmetadata", "loadeddata", "canplay", "canplaythrough"];
        return string.Join('|', title.Split('|').Where(part => !events.Contains(part, StringComparer.Ordinal)));
    }

    [Fact]
    public void AppendErrors_EndTheStreamWithADecodeError()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('video/fake; codecs="f1"');
            await append(buffer, 'init duration=4 v=1:10x10\n');
            buffer.addEventListener('error', () => log.push('buffer error'));
            await append(buffer, 'garbage\n');
            await event(video, 'error');
            log.push(source.readyState, video.error.code);
            try { buffer.appendBuffer(encode('media 1:0:1:k\n')); } catch (e) { log.push(e.name); }
            done();
            """);

        Assert.Equal("durationchange|loadedmetadata|buffer error|error|ended|3|InvalidStateError", document.Title);
    }

    [Fact]
    public void MediaSegmentBeforeTheInitializationSegment_FailsTheElement()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('video/fake; codecs="f1"');
            await append(buffer, 'media 1:0:1:k\n');
            await event(source, 'sourceclose');
            log.push(source.readyState, source.sourceBuffers.length, video.error.code);
            try { buffer.buffered; } catch (e) { log.push(e.name); }
            done();
            """);

        Assert.Equal("closed|0|4|InvalidStateError", document.Title);
    }

    [Fact]
    public void Load_DetachesTheSource()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('video/fake; codecs="f1"');
            await append(buffer, 'init duration=4 a=1\n');
            video.audioTracks.onremovetrack = () => log.push('removetrack');
            video.removeAttribute('src');
            video.load();
            log.push(source.readyState, String(source.duration), source.sourceBuffers.length, video.audioTracks.length);
            source.onsourceclose = () => log.push('sourceclose');
            await event(video, 'emptied');
            done();
            """);

        Assert.Equal("durationchange|loadedmetadata|closed|NaN|0|0|removetrack|sourceclose|emptied", document.Title);
    }

    [Fact]
    public void RemoveSourceBuffer_AbortsTheAppendAndRemovesTheTracks()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('video/fake; codecs="f1"');
            await append(buffer, 'init duration=4 a=1\n');
            for (const type of ['updatestart', 'update', 'updateend', 'abort']) buffer.addEventListener(type, () => log.push(type));
            buffer.appendBuffer(encode('media 1:0:1\n'));
            source.removeSourceBuffer(buffer);
            log.push(buffer.updating, source.sourceBuffers.length, video.audioTracks.length);
            try { source.removeSourceBuffer(buffer); } catch (e) { log.push(e.name); }
            await event(source.sourceBuffers, 'removesourcebuffer');
            done();
            """);

        Assert.Equal("durationchange|loadedmetadata|false|0|0|NotFoundError|updatestart|abort|updateend", document.Title);
    }

    [Fact]
    public void QuotaExceededError_IsThrownWhenTheBufferIsFull()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('audio/fake; codecs="f1"');
            buffer.mode = 'sequence';
            const segment = 'media 1:0:1 1:1:1' + ' '.repeat(1005) + '\n';
            await append(buffer, 'init a=1\n');
            let count = 0;
            try {
              for (; count < 100; count++) await append(buffer, segment);
            } catch (e) {
              log.push(e.name, e instanceof QuotaExceededError, buffer.updating);
            }

            log.push(count, ranges(buffer.buffered));
            done();
            """);

        // The capacity of the source buffers of the fake backend is 12 KiB, and a segment (2 frames of 1 second) has 1023 bytes
        Assert.Equal("QuotaExceededError|true|false|13|[0,26)", WithoutMediaEvents(document.Title));
    }

    [Fact]
    public void QuotaExceededError_CountsTheFramesOfTheSegmentsWithFewBytes()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('audio/fake; codecs="f1"');
            buffer.mode = 'sequence';
            await append(buffer, 'init a=1\n');

            // 250 frames in about 2 KiB: each frame counts 64 bytes, more than the capacity of 12 KiB
            await append(buffer, 'media' + Array.from({ length: 250 }, (_, i) => ' 1:' + i + ':1').join('') + '\n');
            try {
              await append(buffer, 'media 1:0:1\n');
              log.push('appended');
            } catch (e) {
              log.push(e.name);
            }

            done();
            """);

        Assert.Equal("QuotaExceededError", WithoutMediaEvents(document.Title));
    }

    [Fact]
    public void QuotaExceededError_IsThrownWhenTheIncompleteSegmentExceedsTheCapacity()
    {
        var document = Load("""
            await open();
            const buffer = source.addSourceBuffer('audio/fake; codecs="f1"');
            await append(buffer, 'init a=1\n');

            // A segment whose end never comes: its bytes are kept until the capacity (12 KiB) is reached
            await append(buffer, 'media 1:0:1');
            let count = 0;
            try {
              for (; count < 100; count++) await append(buffer, ' '.repeat(1000));
            } catch (e) {
              log.push(e.name, buffer.updating);
            }

            log.push(count);
            done();
            """);

        Assert.Equal("QuotaExceededError|false|12", WithoutMediaEvents(document.Title));
    }

    [Fact]
    public void QuotaExceededError_UsesTheVideoCapacityBeforeTheFirstInitializationSegment()
    {
        var document = Load("""
            await open();
            const videoBuffer = source.addSourceBuffer('video/fake; codecs="f1"');
            const audioBuffer = source.addSourceBuffer('audio/fake; codecs="f1"');
            const segment = (text, length) => {
              const data = new Uint8Array(length).fill(32);
              data.set(encode(text));
              data[length - 1] = 10;
              return data;
            };

            // The tracks are not known yet: the first append (20 MiB of video) fits the capacity of a video buffer (150 MiB)
            videoBuffer.appendBuffer(segment('init v=2:320x240\nmedia 2:0:1:k', 20 * 1024 * 1024));
            await event(videoBuffer, 'updateend');
            log.push(ranges(videoBuffer.buffered));

            // The capacity of a buffer whose tracks are audio tracks is 12 MiB
            await append(audioBuffer, 'init a=1\n');
            try {
              audioBuffer.appendBuffer(segment('media 1:0:1', 13 * 1024 * 1024));
              log.push('appended');
            } catch (e) {
              log.push(e.name);
            }

            done();
            """, new FakeBackend { DefaultCapacity = true });

        Assert.Equal("[0,1)|QuotaExceededError", WithoutMediaEvents(document.Title));
    }

    [Fact]
    public void ManagedMediaSource_StreamsUntilTheElementHasEnoughData()
    {
        var document = Load("""
            const managed = new ManagedMediaSource();
            managed.onstartstreaming = () => log.push('startstreaming');
            managed.onendstreaming = () => log.push('endstreaming');
            video.src = URL.createObjectURL(managed);
            await event(managed, 'sourceopen');
            const buffer = managed.addSourceBuffer('video/fake; codecs="f1"');
            log.push(buffer instanceof ManagedSourceBuffer, managed.streaming);
            buffer.onbufferedchange = e => log.push('bufferedchange +' + ranges(e.addedRanges) + ' -' + ranges(e.removedRanges));
            await append(buffer, 'init duration=2 v=1:10x10\nmedia 1:0:1:k 1:1:1:k\n');
            await event(managed, 'endstreaming');
            buffer.remove(1, 2);
            await event(buffer, 'bufferedchange');
            log.push(managed.streaming);
            done();
            """);

        Assert.Equal("true|true|startstreaming|durationchange|loadedmetadata|bufferedchange +[0,2) -|endstreaming|loadeddata|canplay|canplaythrough|bufferedchange + -[1,2)|false", document.Title);
    }

    [Fact]
    public void Feature_HidesTheInterfaces()
    {
        var document = Load("document.title = [typeof MediaSource, typeof SourceBuffer, typeof ManagedMediaSource, typeof MediaSourceHandle, 'sourceBuffer' in AudioTrack.prototype].join('|');", features: WebPlatformFeatures.Default with { MediaSourceEnabled = false }, prelude: false);
        Assert.Equal("undefined|undefined|undefined|undefined|false", document.Title);
    }

    private const string EncryptedMediaPrelude = """
        const keyId = new Uint8Array(16).fill(1);
        const key = new Uint8Array(16).fill(2);
        const base64url = bytes => btoa(String.fromCharCode(...bytes)).replace(/=+$/, '').replace(/\+/g, '-').replace(/\//g, '_');
        const decode = buffer => new TextDecoder().decode(buffer);
        const keyIdsInitData = encode(JSON.stringify({ kids: [base64url(keyId)] }));
        const license = type => encode(JSON.stringify({ keys: [{ kty: 'oct', kid: base64url(keyId), k: base64url(key) }], type }));
        const configuration = { initDataTypes: ['keyids'], videoCapabilities: [{ contentType: 'video/mp4; codecs="avc1.4d401e"' }] };
        """;

    [Fact]
    public void EncryptedMedia_RequestMediaKeySystemAccess_SelectsTheFirstSupportedConfiguration()
    {
        var document = Load(EncryptedMediaPrelude + """
            for (const [keySystem, configurations] of [['', [configuration]], ['org.w3.clearkey', []], ['com.widevine.alpha', [configuration]], ['ORG.W3.CLEARKEY', [configuration]], ['org.w3.clearkey', [{}]]]) {
              try { await navigator.requestMediaKeySystemAccess(keySystem, configurations); } catch (e) { log.push(e.name); }
            }

            const access = await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [
              { initDataTypes: ['fake'], videoCapabilities: configuration.videoCapabilities },
              { label: 'second', initDataTypes: ['webm', 'keyids'], videoCapabilities: [{ contentType: 'video/mp4; codecs="AVC1.4D401E"' }, { contentType: 'video/mp4; codecs="avc1.4d401e"', encryptionScheme: 'cbcs' }], sessionTypes: ['temporary', 'persistent-license'] },
            ]);
            const result = access.getConfiguration();
            log.push(access.keySystem, result.label, result.initDataTypes.join(','), result.videoCapabilities.map(c => c.contentType + ':' + c.encryptionScheme).join(','), result.persistentState, result.distinctiveIdentifier, result.sessionTypes.join(','));
            log.push(access.getConfiguration() !== result);
            done();
            """);

        Assert.Equal("TypeError|TypeError|NotSupportedError|NotSupportedError|NotSupportedError|org.w3.clearkey|second|webm,keyids|video/mp4; codecs=\"avc1.4d401e\":cbcs|required|not-allowed|temporary,persistent-license|true", document.Title);
    }

    [Fact]
    public void EncryptedMedia_ClearKeySession_SendsTheLicenseRequestAndUsesTheKeysOfTheLicense()
    {
        var document = Load(EncryptedMediaPrelude + """
            const access = await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [configuration]);
            const keys = await access.createMediaKeys();
            try { keys.createSession('persistent-license'); } catch (e) { log.push(e.name); }
            log.push(await keys.setServerCertificate(new Uint8Array(4)), await keys.getStatusForPolicy({ minHdcpVersion: '1.0' }));

            const session = keys.createSession();
            try { await session.update(license()); } catch (e) { log.push(e.name); }
            try { await session.generateRequest('keyids', encode('{"kids":["not base64url!"]}')); } catch (e) { log.push(e.name); }

            const other = keys.createSession();
            other.generateRequest('keyids', keyIdsInitData);
            const message = await event(other, 'message');
            log.push(message.messageType, decode(message.message), /^[0-9]+$/.test(other.sessionId), String(other.expiration));
            try { await other.update(encode('{"keys":[{"kty":"oct","kid":"AQ","k":"AQ"}]}')); } catch (e) { log.push(e.name); }

            const statuses = event(other, 'keystatuseschange');
            await other.update(license());
            await statuses;
            log.push(other.keyStatuses.size, other.keyStatuses.get(keyId), other.keyStatuses.has(new Uint8Array(16)), [...other.keyStatuses.keys()].map(k => base64url(new Uint8Array(k))).join(','));

            await other.close();
            log.push(await other.closed, other.keyStatuses.size);
            try { await other.update(license()); } catch (e) { log.push(e.name); }
            done();
            """);

        Assert.Equal("NotSupportedError|false|usable|InvalidStateError|TypeError|license-request|{\"kids\":[\"AQEBAQEBAQEBAQEBAQEBAQ\"],\"type\":\"temporary\"}|true|NaN|TypeError|1|usable|false|AQEBAQEBAQEBAQEBAQEBAQ|closed-by-application|0|InvalidStateError", document.Title);
    }

    [Fact]
    public void EncryptedMedia_Playback_WaitsForTheKeyOfTheEncryptedFrames()
    {
        var document = Load(EncryptedMediaPrelude + """
            const keys = await (await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [configuration])).createMediaKeys();
            await video.setMediaKeys(keys);
            log.push(video.mediaKeys === keys);
            video.onencrypted = e => log.push('encrypted:' + e.initDataType + ':' + decode(e.initData));
            video.onwaitingforkey = () => log.push('waitingforkey:' + video.currentTime + ':' + video.readyState);
            await open();
            const buffer = source.addSourceBuffer('video/mp4; codecs="avc1.4d401e"');
            await append(buffer, 'init duration=3 v=1:10x10 keyids=01010101010101010101010101010101\nmedia 1:0:1:k 1:1:1:k:e=01010101010101010101010101010101 1:2:1:e=01010101010101010101010101010101\n');
            source.endOfStream();
            video.play();
            await event(video, 'waitingforkey');
            log.push('buffered=' + ranges(video.buffered));
            const session = keys.createSession();
            session.generateRequest('keyids', keyIdsInitData);
            await event(session, 'message');
            await session.update(license());
            await event(video, 'ended');
            log.push('t=' + video.currentTime);
            done();
            """);

        Advance(5);

        // The playback stops at the first encrypted frame, with the data of the current position (HAVE_CURRENT_DATA), and
        // resumes once a session has the key
        Assert.Equal("true|durationchange|loadedmetadata|encrypted:keyids:{\"kids\":[\"AQEBAQEBAQEBAQEBAQEBAQ\"]}|waiting|loadeddata|canplay|playing|canplaythrough|waitingforkey:1:2|buffered=[0,3)|waiting|canplay|playing|canplaythrough|ended|t=3", document.Title);
    }

    [Fact]
    public void EncryptedMedia_FrameThatCannotBeDecrypted_IsADecodeError()
    {
        var document = Load(EncryptedMediaPrelude + """
            const keys = await (await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [configuration])).createMediaKeys();
            const session = keys.createSession();
            session.generateRequest('keyids', keyIdsInitData);
            await event(session, 'message');
            await session.update(license());
            await video.setMediaKeys(keys);
            await open();
            const buffer = source.addSourceBuffer('video/mp4; codecs="avc1.4d401e"');
            const error = event(video, 'error');
            await append(buffer, 'init duration=2 v=1:10x10\nmedia 1:0:1:k:e=01010101010101010101010101010101!\n');
            await error;
            log.push('code=' + video.error.code);
            done();
            """);

        Assert.Equal("durationchange|loadedmetadata|error|code=3", document.Title);
    }

    [Fact]
    public void EncryptedMedia_PersistentLicense_LoadsTheKeysOfSeveralUpdates()
    {
        const string PersistentPrelude = EncryptedMediaPrelude + """
            const persistentConfiguration = { ...configuration, persistentState: 'required', sessionTypes: ['persistent-license'] };
            const keys = await (await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [persistentConfiguration])).createMediaKeys();
            """;
        var storage = new InMemoryMediaKeysStorageBackend();

        // Two licenses of 80 keys whose IDs have 512 bytes: each one is smaller than 64 KiB, the stored record of the 160 keys is not
        var first = Load(PersistentPrelude + """
            const licenseOf = (from, count) => encode(JSON.stringify({ type: 'persistent-license', keys: Array.from({ length: count }, (_, i) => {
              const id = new Uint8Array(512).fill(7);
              id[0] = (from + i) & 255;
              id[1] = (from + i) >> 8;
              return { kty: 'oct', kid: base64url(id), k: base64url(key) };
            }) }));
            const session = keys.createSession('persistent-license');
            session.generateRequest('keyids', keyIdsInitData);
            await event(session, 'message');
            const licenses = [licenseOf(0, 80), licenseOf(80, 80)];
            log.push(licenses.every(l => l.byteLength < 65536));
            await session.update(licenses[0]);
            await session.update(licenses[1]);
            log.push(session.keyStatuses.size);
            await session.close();
            log.push(session.sessionId);
            done();
            """, mediaKeysStorage: storage);
        var parts = first.Title.Split('|');
        Assert.Equal("true|160", string.Join('|', parts[..^1]));

        var second = Load(PersistentPrelude + "const session = keys.createSession('persistent-license'); log.push(await session.load('" + parts[^1] + "'), session.keyStatuses.size); done();", mediaKeysStorage: storage);
        Assert.Equal("true|160", second.Title);

        // The largest session (1024 keys whose IDs have 512 bytes) fits in the limit of the stored records
        var largest = Enumerable.Range(0, ClearKey.MaxKeyCount).Select(i =>
        {
            var keyId = new byte[ClearKey.MaxKeyIdLength];
            keyId[0] = (byte)i;
            keyId[1] = (byte)(i >> 8);
            return new ClearKeyKey(keyId, new byte[ClearKey.KeyLength]);
        }).ToList();
        var record = ClearKey.SerializeStoredSession(largest, releasedKeyIds: null);
        Assert.InRange(record.Length, ClearKey.MaxResponseLength + 1, ClearKey.MaxStoredSessionLength);
        Assert.Equal(ClearKey.MaxKeyCount, ClearKey.ParseStoredSession(record)?.Keys?.Count);
        Assert.Null(ClearKey.ParseResponse(record));
    }

    [Fact]
    public void EncryptedMedia_PersistentLicense_IsLimitedByTheQuotaOfTheStorage()
    {
        const string PersistentPrelude = EncryptedMediaPrelude + """
            const persistentConfiguration = { ...configuration, persistentState: 'required', sessionTypes: ['persistent-license'] };
            const keys = await (await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [persistentConfiguration])).createMediaKeys();
            """;
        var document = Load(PersistentPrelude + """
            const session = keys.createSession('persistent-license');
            session.generateRequest('keyids', keyIdsInitData);
            await event(session, 'message');
            try { await session.update(license('persistent-license')); } catch (e) { log.push(e.name); }
            done();
            """, mediaKeysStorage: new InMemoryMediaKeysStorageBackend { Quota = 16 });
        Assert.Equal("QuotaExceededError", document.Title);

        // The quota applies to each origin; a session that replaces another one counts the difference of their sizes
        var storage = new InMemoryMediaKeysStorageBackend { Quota = 1000 };
        storage.Save("https://example.com", "org.w3.clearkey", "1", new byte[600]);
        Assert.Throws<QuotaExceededError>(() => storage.Save("https://example.com", "org.w3.clearkey", "2", new byte[600]));
        Assert.False(storage.Exists("https://example.com", "org.w3.clearkey", "2"));
        storage.Save("https://other.example", "org.w3.clearkey", "2", new byte[600]);
        storage.Save("https://example.com", "org.w3.clearkey", "1", new byte[100]);
        storage.Save("https://example.com", "org.w3.clearkey", "2", new byte[600]);
        Assert.True(storage.Delete("https://example.com", "org.w3.clearkey", "2"));
        storage.Save("https://example.com", "org.w3.clearkey", "3", new byte[600]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EncryptedMedia_PersistentLicense_IsReleasedWhenItsDocumentIsDestroyed(bool navigate)
    {
        const string PersistentPrelude = EncryptedMediaPrelude + """
            const persistentConfiguration = { ...configuration, persistentState: 'required', sessionTypes: ['persistent-license'] };
            const keys = await (await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [persistentConfiguration])).createMediaKeys();
            """;
        var storage = new InMemoryMediaKeysStorageBackend();

        // The session is stored, and never closed
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, MediaBackend = new FakeBackend(), MediaKeysStorage = storage, TimeProvider = _clock, UnhandledScriptError = (_, error) => _errors.Add(error) });
        var first = context.Navigate("https://example.com/", _ => Prelude + "<script>(async () => {" + PersistentPrelude + """
            const session = keys.createSession('persistent-license');
            session.generateRequest('keyids', keyIdsInitData);
            await event(session, 'message');
            await session.update(license('persistent-license'));
            log.push(session.sessionId);
            done();
            """ + "})().catch(e => document.title = 'FAILED: ' + e);</script>");
        Advance(0.01);
        var sessionId = first.Title;
        Assert.Matches("^[0-9]+$", sessionId);

        // A navigation does not keep the document in the back/forward cache (it holds the license): it is destroyed, as when its browsing context is closed
        if (navigate)
        {
            context.Navigate("https://example.com/next", _ => "<p>next</p>");
        }
        else
        {
            context.Dispose();
        }

        Advance(0.01);
        var second = Load(PersistentPrelude + "log.push(await keys.createSession('persistent-license').load('" + sessionId + "')); done();", mediaKeysStorage: storage);
        Assert.Equal("true", second.Title);
    }

    [Fact]
    public void EncryptedMedia_PersistentLicense_IsOnlyLoadedInItsStoragePartition()
    {
        #region WebPlatform_EncryptedMediaStorage
        // The persistent-license sessions of Clear Key, shared by the browsing contexts (e.g. a database to keep them between runs)
        var storage = new InMemoryMediaKeysStorageBackend();
        var options = new BrowsingContextOptions
        {
            MediaKeysStorage = storage,
        };
        #endregion

        Assert.Same(storage, options.MediaKeysStorage);

        const string PersistentPrelude = EncryptedMediaPrelude + """
            const persistentConfiguration = { ...configuration, persistentState: 'required', sessionTypes: ['persistent-license'] };
            const keys = await (await navigator.requestMediaKeySystemAccess('org.w3.clearkey', [persistentConfiguration])).createMediaKeys();
            """;
        var first = Load(PersistentPrelude + """
            const session = keys.createSession('persistent-license');
            session.generateRequest('keyids', keyIdsInitData);
            const message = await event(session, 'message');
            log.push(decode(message.message));
            try { await session.update(license('temporary')); } catch (e) { log.push(e.name); }
            await session.update(license('persistent-license'));
            await session.close();
            log.push(session.sessionId);
            done();
            """, mediaKeysStorage: storage);
        var parts = first.Title.Split('|');
        Assert.Equal("{\"kids\":[\"AQEBAQEBAQEBAQEBAQEBAQ\"],\"type\":\"persistent-license\"}|TypeError", string.Join('|', parts[..^1]));
        var sessionId = parts[^1];

        // Another origin cannot load the session
        var other = Load(PersistentPrelude + "log.push(await keys.createSession('persistent-license').load('" + sessionId + "')); done();", url: "https://other.example/", mediaKeysStorage: storage);
        Assert.Equal("false", other.Title);

        // The origin of the session loads it: its key is usable, until remove() destroys the license and the acknowledgement of the release clears the session
        var second = Load(PersistentPrelude + """
            const session = keys.createSession('persistent-license');
            try { await keys.createSession().load('SESSION'); } catch (e) { log.push(e.name); }
            log.push(await session.load('
            """ + sessionId + """
            '), session.keyStatuses.get(keyId));
            await session.remove();
            const message = await event(session, 'message');
            log.push(message.messageType, decode(message.message), session.keyStatuses.size);
            await session.update(message.message);
            log.push(await session.closed, await keys.createSession('persistent-license').load(session.sessionId));
            done();
            """, mediaKeysStorage: storage);
        Assert.Equal("NotSupportedError|true|usable|license-release|{\"kids\":[\"AQEBAQEBAQEBAQEBAQEBAQ\"]}|0|release-acknowledged|false", second.Title);
    }

    [Fact]
    public void EncryptedMedia_CodedFrame_DescribesTheCommonEncryption()
    {
        #region WebPlatform_EncryptedMediaFrames
        // A frame of a media segment encrypted with the Common Encryption (cenc): AES-CTR on the bytes after the clear header of
        // each subsample. The library decrypts it with the keys of the sessions of the MediaKeys of the media element, and the
        // playback waits until a session has the key.
        byte[] keyId = [0xad, 0x13, 0xf9, 0xea, 0x2b, 0xe6, 0x98, 0xb8, 0x75, 0xf5, 0x04, 0xa8, 0xe3, 0xcc, 0xea, 0x64];
        byte[] initializationVector = [0, 0, 0, 0, 0, 0, 0, 1];
        byte[] data = new byte[100];
        var frame = new MediaCodedFrame(TrackId: 1, PresentationTimestamp: 0, DecodeTimestamp: 0, Duration: 0.04, IsRandomAccessPoint: true)
        {
            Encryption = new MediaSampleEncryption(MediaEncryptionScheme.Cenc, keyId, initializationVector, [new MediaSubsample(ClearBytes: 5, ProtectedBytes: 95)]),
            Data = data,
        };
        #endregion

        Assert.Equal(MediaEncryptionScheme.Cenc, frame.Encryption.Scheme);
        Assert.Equal(95, frame.Encryption.Subsamples[0].ProtectedBytes);
        Assert.Throws<ArgumentException>(() => new MediaSampleEncryption(MediaEncryptionScheme.Cbcs, keyId, initializationVector));
    }

    [Theory]
    [InlineData(0, 1, 32)]
    [InlineData(0, 9, 16)]
    [InlineData(0, 15, 160)]
    public void EncryptedMedia_SampleDecryptor_RejectsAPatternWithoutEncryptedBlocks(int crypt, int skip, int length)
    {
        var encryption = new MediaSampleEncryption(MediaEncryptionScheme.Cbcs, new byte[16], new byte[16]) { CryptByteBlock = crypt, SkipByteBlock = skip };
        var sample = new byte[length];
        Assert.False(MediaSampleDecryptor.TryDecrypt(encryption, new byte[16], sample, sample));
    }

    [Fact]
    public void EncryptedMedia_SampleDecryptor_DecryptsCencAndCbcs()
    {
        // NIST SP 800-38A F.5.1 (CTR-AES128) and F.2.1 (CBC-AES128)
        var key = Convert.FromHexString("2b7e151628aed2a6abf7158809cf4f3c");
        var keyId = new byte[16];
        var counter = Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");
        var ctrCiphertext = Convert.FromHexString("874d6191b620e3261bef6864990db6ce9806f66b7970fdff8617187bb9fffdff");
        var plaintext = Convert.FromHexString("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e51");

        var whole = ctrCiphertext.ToArray();
        Assert.True(MediaSampleDecryptor.TryDecrypt(new MediaSampleEncryption(MediaEncryptionScheme.Cenc, keyId, counter), key, whole, whole));
        Assert.Equal(plaintext, whole);

        // The protected ranges of the subsamples form one key stream; the clear bytes are kept
        byte[] sample = [0xAA, .. ctrCiphertext[..10], 0xBB, 0xCC, .. ctrCiphertext[10..]];
        var decrypted = new byte[sample.Length];
        Assert.True(MediaSampleDecryptor.TryDecrypt(new MediaSampleEncryption(MediaEncryptionScheme.Cenc, keyId, counter, [new MediaSubsample(1, 10), new MediaSubsample(2, 22)]), key, sample, decrypted));
        Assert.Equal([0xAA, .. plaintext[..10], 0xBB, 0xCC, .. plaintext[10..]], decrypted);
        Assert.False(MediaSampleDecryptor.TryDecrypt(new MediaSampleEncryption(MediaEncryptionScheme.Cenc, keyId, counter, [new MediaSubsample(1, 10)]), key, sample, decrypted));

        // cbcs with the pattern 1:1: the first block is decrypted, the second one is clear, the last partial block is clear
        var iv = Convert.FromHexString("000102030405060708090a0b0c0d0e0f");
        byte[] cbcs = [.. Convert.FromHexString("7649abac8119b246cee98e9b12e9197d"), .. plaintext[16..], 1, 2, 3];
        Assert.True(MediaSampleDecryptor.TryDecrypt(new MediaSampleEncryption(MediaEncryptionScheme.Cbcs, keyId, iv) { CryptByteBlock = 1, SkipByteBlock = 1 }, key, cbcs, cbcs));
        Assert.Equal([.. plaintext, 1, 2, 3], cbcs);
    }

    [Fact]
    public void EncryptedMedia_ClearKeyInitData_IsValidatedAndBounded()
    {
        byte[] commonPssh = [0x00, 0x00, 0x00, 0x34, .. "pssh"u8, 0x01, 0x00, 0x00, 0x00, 0x10, 0x77, 0xEF, 0xEC, 0xC0, 0xB2, 0x4D, 0x02, 0xAC, 0xE3, 0x3C, 0x1E, 0x52, 0xE2, 0xFB, 0x4B, 0x00, 0x00, 0x00, 0x01, .. new byte[16], 0x00, 0x00, 0x00, 0x00];
        Assert.Equal([new byte[16]], ClearKey.ExtractKeyIds("cenc", commonPssh));

        // The pssh box of another key system is valid but gives no key ID; a box whose size does not match is not valid
        byte[] otherPssh = [0x00, 0x00, 0x00, 0x20, .. "pssh"u8, 0x00, 0x00, 0x00, 0x00, .. Enumerable.Repeat((byte)0x55, 16), 0x00, 0x00, 0x00, 0x00];
        Assert.Empty(ClearKey.ExtractKeyIds("cenc", otherPssh)!);
        Assert.Null(ClearKey.ExtractKeyIds("cenc", [0x00, 0x00, 0xFF, 0xFF, .. commonPssh[4..]]));
        Assert.Null(ClearKey.ExtractKeyIds("cenc", [.. commonPssh, 0x00]));

        Assert.Equal([[1, 2]], ClearKey.ExtractKeyIds("keyids", """{"kids":["AQI"]}"""u8));
        Assert.Null(ClearKey.ExtractKeyIds("keyids", """{"kids":["AQI="]}"""u8));
        Assert.Null(ClearKey.ExtractKeyIds("keyids", """{"kids":[]}"""u8));
        Assert.Null(ClearKey.ExtractKeyIds("keyids", Encoding.UTF8.GetBytes("{\"kids\":[\"" + new string('A', 800) + "\"]}")));
        Assert.Equal([[7]], ClearKey.ExtractKeyIds("webm", [7]));
        Assert.Null(ClearKey.ExtractKeyIds("webm", new byte[ClearKey.MaxInitDataLength + 1]));

        Assert.Equal(16, ClearKey.ParseResponse("""{"keys":[{"kty":"oct","kid":"AQI","k":"AAAAAAAAAAAAAAAAAAAAAA"}],"type":"persistent-license"}"""u8)!.Keys![0].Key.Length);
        Assert.Null(ClearKey.ParseResponse("""{"keys":[{"kty":"RSA","kid":"AQI","k":"AAAAAAAAAAAAAAAAAAAAAA"}]}"""u8));
        Assert.Equal([[1, 2]], ClearKey.ParseResponse("""{"kids":["AQI"]}"""u8)!.ReleasedKeyIds);
        Assert.Null(ClearKey.ParseResponse("[]"u8));

        // The JSON is UTF-8 decoded: an invalid sequence in a string is replaced, a byte order mark is removed
        Assert.Null(ClearKey.ExtractKeyIds("keyids", [.. "{\"kids\":[\"A"u8, 0xF0, .. "\"]}"u8]));
        Assert.Null(ClearKey.ParseResponse([.. "{\"type\":\""u8, 0xA3, .. "\",\"keys\":[]}"u8]));
        Assert.Equal([[1, 2]], ClearKey.ParseResponse([0xEF, 0xBB, 0xBF, .. "{\"kids\":[\"AQI\"],\"x\":\""u8, 0xFF, .. "\"}"u8])!.ReleasedKeyIds);
    }

    [Fact]
    public void EncryptedMedia_ClearKeyJson_LoneSurrogates()
    {
        Assert.Equal([[1, 2]], ClearKey.ExtractKeyIds("keyids", """{"ki\uD800ds":[],"kids":["AQI"]}"""u8));
        Assert.Null(ClearKey.ExtractKeyIds("keyids", """{"kids":["\uD800"]}"""u8));
        Assert.Equal([[1, 2]], ClearKey.ParseResponse("""{"k\uD800eys":[],"kids":["AQI"]}"""u8)!.ReleasedKeyIds);
        Assert.Null(ClearKey.ParseResponse("""{"keys":[{"kty":"\uD800","kid":"AQI","k":"AAAAAAAAAAAAAAAAAAAAAA"}]}"""u8));
        Assert.Null(ClearKey.ParseResponse("""{"keys":[],"type":"\uD800"}"""u8));
    }

    private sealed class BackendWithoutMediaSource : MediaBackend
    {
        public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs) => MediaTypeSupport.Probably;

        public override MediaPlayer? CreatePlayer(MediaResource resource) => null;
    }

    private sealed class FakeBackend : MediaBackend
    {
        /// <summary>Whether the source buffers have the default capacity of the library (instead of 12 KiB).</summary>
        public bool DefaultCapacity { get; init; }

        public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs)
        {
            if (mimeType is not ("video/fake" or "audio/fake" or "video/mp4" or "audio/mp4"))
                return MediaTypeSupport.NotSupported;

            return codecs.Count == 0 ? MediaTypeSupport.Maybe : MediaTypeSupport.Probably;
        }

        public override MediaPlayer? CreatePlayer(MediaResource resource) => null;

        public override MediaSegmentParser? CreateSegmentParser(string mimeType, IReadOnlyList<string> codecs) => mimeType is "video/fake" or "audio/fake" or "video/mp4" or "audio/mp4" ? new FakeParser(DefaultCapacity ? null : 12 * 1024) : null;
    }

    /// <summary>Each line of the byte stream is a segment.</summary>
    private sealed class FakeParser(long? capacity) : MediaSegmentParser
    {
        private readonly HashSet<long> _audioTracks = [];

        /// <summary>A small capacity (12 KiB), to fill a source buffer with a few appends.</summary>
        public override long? BufferCapacity => capacity;

        public override MediaSegmentParseResult Parse(ReadOnlyMemory<byte> input)
        {
            var span = input.Span;
            var end = span.IndexOf((byte)'\n');
            if (end < 0)
                return MediaSegmentParseResult.NeedMoreData(isParsingMediaSegment: span.StartsWith("media"u8));

            var parts = Encoding.UTF8.GetString(span[..end]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (parts.FirstOrDefault())
            {
                case "init":
                {
                    var duration = double.NaN;
                    var tracks = new List<MediaSegmentTrack>();
                    var initData = new List<MediaEncryptionInitData>();
                    foreach (var part in parts.Skip(1))
                    {
                        var value = part[(part.IndexOf('=', StringComparison.Ordinal) + 1)..];
                        if (part.StartsWith("keyids=", StringComparison.Ordinal))
                        {
                            initData.Add(new MediaEncryptionInitData("keyids", Encoding.UTF8.GetBytes("{\"kids\":[\"" + System.Buffers.Text.Base64Url.EncodeToString(Convert.FromHexString(value)) + "\"]}")));
                        }
                        else if (part.StartsWith("duration=", StringComparison.Ordinal))
                        {
                            duration = double.Parse(value, CultureInfo.InvariantCulture);
                        }
                        else if (part.StartsWith("a=", StringComparison.Ordinal))
                        {
                            tracks.Add(new MediaSegmentTrack(long.Parse(value, CultureInfo.InvariantCulture), IsVideo: false, "main", Language: "en"));
                            _audioTracks.Add(tracks[^1].Id);
                        }
                        else if (part.StartsWith("v=", StringComparison.Ordinal))
                        {
                            var fields = value.Split(':', 'x');
                            tracks.Add(new MediaSegmentTrack(long.Parse(fields[0], CultureInfo.InvariantCulture), IsVideo: true, "main", VideoWidth: int.Parse(fields[1], CultureInfo.InvariantCulture), VideoHeight: int.Parse(fields[2], CultureInfo.InvariantCulture)));
                        }
                    }

                    return MediaSegmentParseResult.Initialization(end + 1, new MediaInitializationSegment(tracks, duration) { InitData = initData });
                }

                case "media":
                {
                    var frames = new List<MediaCodedFrame>();
                    foreach (var part in parts.Skip(1))
                    {
                        var fields = part.Split(':');
                        var track = long.Parse(fields[0], CultureInfo.InvariantCulture);
                        var timestamp = double.Parse(fields[1], CultureInfo.InvariantCulture);
                        var frame = new MediaCodedFrame(track, timestamp, timestamp, double.Parse(fields[2], CultureInfo.InvariantCulture), IsRandomAccessPoint: fields.Contains("k") || _audioTracks.Contains(track));
                        if (fields.FirstOrDefault(field => field.StartsWith("e=", StringComparison.Ordinal)) is { } encrypted)
                        {
                            // A frame of 16 bytes encrypted with AES-CTR; "!" gives subsamples that do not cover the frame
                            var corrupted = encrypted.EndsWith('!', StringComparison.Ordinal);
                            var keyId = Convert.FromHexString(encrypted[2..].TrimEnd('!'));
                            frame = frame with
                            {
                                Encryption = new MediaSampleEncryption(MediaEncryptionScheme.Cenc, keyId, new byte[8], corrupted ? [new MediaSubsample(1, 1)] : null),
                                Data = new byte[16],
                            };
                        }

                        frames.Add(frame);
                    }

                    return MediaSegmentParseResult.Media(end + 1, frames);
                }

                default:
                    return MediaSegmentParseResult.Error("Unknown segment");
            }
        }
    }
}
