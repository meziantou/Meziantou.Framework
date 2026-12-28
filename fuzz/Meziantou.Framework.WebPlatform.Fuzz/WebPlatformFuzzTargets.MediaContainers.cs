using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.Media.Containers;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The containers of the media resources read by MetadataMediaBackend (ISO BMFF, Matroska/WebM, Ogg, RIFF/WAVE, MPEG audio,
// FLAC, ADTS) and the byte stream formats of the Media Source Extensions (ISO BMFF, WebM, MPEG audio, ADTS)
public static partial class WebPlatformFuzzTargets
{
    private static readonly string[] MediaSegmentTypes = ["video/mp4", "video/webm", "audio/mpeg", "audio/aac"];

    /// <summary>The tokens of the media containers: the signatures, the box types of ISO BMFF, the element IDs of EBML, the headers of the audio streams.</summary>
    private static byte[][] MediaContainerTokens =>
    FuzzDictionary.Binary([
        "OggS", "RIFF", "WAVE", "fmt ", "data", "fact", "fLaC", "ID3", "Xing", "Info", "VBRI", "LAME", "\u0001vorbis", "OpusHead", "\u0080theora", "\u007FFLAC", "Speex   ",
        "ftyp", "styp", "moov", "moof", "mdat", "mvhd", "mvex", "mehd", "trex", "trak", "tkhd", "edts", "elst", "mdia", "mdhd", "elng", "hdlr", "vide", "soun",
        "minf", "stbl", "stsd", "stts", "ctts", "stsz", "stsc", "stco", "co64", "stss", "avc1", "avc3", "avcC", "vp08", "vp09", "av01", "mp4a", "Opus", "pasp",
        "encv", "enca", "sinf", "frma", "schm", "schi", "tenc", "pssh", "senc", "saiz", "saio", "sgpd", "sbgp", "seig", "cenc", "cbcs", "mfhd", "traf", "tfhd", "tfdt", "trun", "sidx",
        FuzzDictionary.Bytes([0x1A, 0x45, 0xDF, 0xA3]), FuzzDictionary.Bytes([0x18, 0x53, 0x80, 0x67]), FuzzDictionary.Bytes([0x15, 0x49, 0xA9, 0x66]),
        FuzzDictionary.Bytes([0x16, 0x54, 0xAE, 0x6B]), FuzzDictionary.Bytes([0x1F, 0x43, 0xB6, 0x75]), FuzzDictionary.Bytes([0x2A, 0xD7, 0xB1]),
        FuzzDictionary.Bytes([0x44, 0x89]), FuzzDictionary.Bytes([0xAE]), FuzzDictionary.Bytes([0xD7]), FuzzDictionary.Bytes([0x86]), FuzzDictionary.Bytes([0xE0]),
        FuzzDictionary.Bytes([0xB0]), FuzzDictionary.Bytes([0xBA]), FuzzDictionary.Bytes([0xA3]), FuzzDictionary.Bytes([0xA0]), FuzzDictionary.Bytes([0xA1]),
        FuzzDictionary.Bytes([0x9B]), FuzzDictionary.Bytes([0xE7]), FuzzDictionary.Bytes([0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]),
        FuzzDictionary.Bytes([0x9D, 0x01, 0x2A]), FuzzDictionary.Bytes([0xFF, 0xFB, 0x90, 0x00]), FuzzDictionary.Bytes([0xFF, 0xF1, 0x50, 0x80]),
    ]);

    /// <summary>
    /// Reads the metadata of a media file: the container is the sniffed one, there are 1 to 64 tracks, the duration is unknown
    /// or not negative, the audio tracks have no size, the sizes of the video start at 0 and are sorted by time, and the
    /// result does not depend on the run. A prefix of the file (a resource that is not complete) is read too: when it has
    /// the entire description of the tracks (the movie box of MP4, the Tracks element of WebM, the first pages of Ogg), it has
    /// the tracks of the file. The answer of <see cref="MetadataMediaBackend.Match"/> agrees with the metadata, with
    /// <see cref="MetadataMediaBackend.CreatePlayer"/> and with the backend combined by <see cref="MediaBackend.Combine"/>.
    /// </summary>
    [FuzzTarget("webplatform-media-container", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetMediaContainerSeeds))]
    [FuzzDictionary(nameof(MediaContainerTokens))]
    public static void MediaContainerTarget(ReadOnlySpan<byte> data)
    {
        var container = MediaContainer.SniffContainer(data);
        var info = MediaContainer.Parse(data);
        CheckMediaContainerInfo(info, container);

        var again = MediaContainer.Parse(data);
        FuzzAssert.Equal(info is null, again is null, "Parse is not deterministic");
        if (info is not null)
        {
            FuzzAssert.Equal(info.Duration, again!.Duration, "Parse is not deterministic");
            FuzzAssert.True(info.Tracks.SequenceEqual(again.Tracks) && info.VideoSizes.SequenceEqual(again.VideoSizes), "Parse is not deterministic");
        }

        var prefix = data[..(data.Length / 2)];
        var prefixInfo = MediaContainer.Parse(prefix);
        CheckMediaContainerInfo(prefixInfo, MediaContainer.SniffContainer(prefix));
        if (prefixInfo is { HasAllTracks: true, Container: "mp4" or "webm" or "ogg" } && info is not null && info.Container == prefixInfo.Container)
        {
            FuzzAssert.True(prefixInfo.Tracks.Select(track => (track.Id, track.IsVideo, track.Codec)).SequenceEqual(info.Tracks.Select(track => (track.Id, track.IsVideo, track.Codec))), "A prefix that has all the tracks does not have the tracks of the file");
        }

        var bytes = data.ToArray();
        var match = CheckMediaResourceMatch(bytes, isComplete: true);
        FuzzAssert.Equal(info is not null, match is MediaResourceMatch.Supported, "Match does not agree with the metadata of a complete resource");

        var prefixMatch = CheckMediaResourceMatch(bytes.AsMemory(0, prefix.Length), isComplete: false);
        FuzzAssert.Equal(prefixInfo is { HasAllTracks: true }, prefixMatch is MediaResourceMatch.Supported, "Match does not agree with the metadata of an incomplete resource");
        if (prefixMatch is MediaResourceMatch.NotSupported)
        {
            FuzzAssert.True(prefix.Length >= MediaContainer.SignatureLength && MediaContainer.SniffContainer(prefix) is null, "An incomplete resource of a known container is not supported");
        }
    }

    private static MediaResourceMatch CheckMediaResourceMatch(ReadOnlyMemory<byte> content, bool isComplete)
    {
        var resource = new MediaResource("https://example.com/", contentType: null, content, isComplete, isVideoElement: true, TimeProvider.System);
        var match = MetadataMediaBackend.Instance.Match(resource);
        FuzzAssert.True(!isComplete || match is not MediaResourceMatch.NeedMoreData, "A complete resource needs more data");
        FuzzAssert.Equal(match, MediaBackend.Combine(MetadataMediaBackend.Instance).Match(resource), "The combined backend does not agree with its backend");
        using var player = MetadataMediaBackend.Instance.CreatePlayer(resource);
        FuzzAssert.Equal(match is MediaResourceMatch.Supported, player is not null, "Match does not agree with CreatePlayer");
        return match;
    }

    private static void CheckMediaContainerInfo(MediaContainerInfo? info, string? container)
    {
        if (info is null)
            return;

        FuzzAssert.Equal(container, info.Container, "The container is not the sniffed one");
        FuzzAssert.True(info.Tracks.Count is > 0 and <= MediaContainer.MaxTracks, "The number of tracks is out of the limits");
        FuzzAssert.True(double.IsNaN(info.Duration) || (double.IsFinite(info.Duration) && info.Duration >= 0), "The duration is negative or infinite");
        foreach (var track in info.Tracks)
        {
            FuzzAssert.True(track.Width >= 0 && track.Height >= 0, "A track has a negative size");
            FuzzAssert.True(track.IsVideo || (track.Width == 0 && track.Height == 0), "An audio track has a size");
        }

        var sizes = info.VideoSizes;
        FuzzAssert.Equal(info.FirstVideoTrack is not null, sizes.Count > 0, "The sizes of the video do not match the video tracks");
        FuzzAssert.True(sizes.Count <= MediaContainer.MaxVideoSizes + 1, "Too many sizes of the video");
        for (var i = 0; i < sizes.Count; i++)
        {
            FuzzAssert.True(sizes[i].Width >= 0 && sizes[i].Height >= 0, "A size of the video is negative");
            FuzzAssert.True(double.IsFinite(sizes[i].Time) && sizes[i].Time >= 0, "A size of the video has an invalid time");
            FuzzAssert.True(i == 0 ? sizes[i].Time == 0 : sizes[i].Time >= sizes[i - 1].Time, "The sizes of the video are not sorted by time");
        }
    }

    /// <summary>
    /// Runs the segment parser loop of a <c>SourceBuffer</c> (the first byte selects the type: MP4, WebM, MPEG audio or ADTS)
    /// on the rest of the input, appended in two chunks: the parser consumes at most the bytes it is given, the coded frames
    /// have finite timestamps, a duration that is not negative and the ID of a track of the last initialization segment. The
    /// loop stops where the SourceBuffer runs the append error algorithm.
    /// </summary>
    [FuzzTarget("webplatform-media-segments", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetMediaSegmentsSeeds))]
    [FuzzDictionary(nameof(MediaContainerTokens))]
    public static void MediaSegmentsTarget(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var type = MediaSegmentTypes[data[0] % MediaSegmentTypes.Length];
        using var parser = MetadataMediaBackend.Instance.CreateSegmentParser(type, []);
        if (parser is null)
            return;

        var input = data[1..].ToArray();
        var split = input.Length / 2;
        var buffer = new List<byte>();
        HashSet<long>? trackIds = null;
        var madeProgress = true;
        foreach (var chunk in (ReadOnlyMemory<byte>[])[input.AsMemory(0, split), input.AsMemory(split)])
        {
            buffer.AddRange(chunk.Span);
            for (var iteration = 0; iteration < 100_000 && buffer.Count > 0; iteration++)
            {
                var result = parser.Parse(buffer.ToArray());
                FuzzAssert.True(result.ByteCount >= 0 && result.ByteCount <= buffer.Count, "The parser consumes more bytes than it is given");
                if (result.Status is MediaSegmentParseStatus.NeedMoreData)
                    break;

                if (result.Status is MediaSegmentParseStatus.Error)
                    return;

                if (result.InitializationSegment is { } segment)
                {
                    // An initialization segment without track is an append error of the SourceBuffer
                    if (segment.Tracks.Count == 0)
                        return;

                    trackIds = [.. segment.Tracks.Select(track => track.Id)];
                    FuzzAssert.True(double.IsNaN(segment.Duration) || segment.Duration >= 0, "The duration of an initialization segment is negative");
                }

                // A frame has at least a byte in the file, and a parser that is given few bytes does not create many frames
                FuzzAssert.True(result.Frames.Count <= result.ByteCount, $"The {result.ByteCount} bytes of a segment give {result.Frames.Count} coded frames");
                foreach (var frame in result.Frames)
                {
                    FuzzAssert.True(double.IsFinite(frame.PresentationTimestamp) && double.IsFinite(frame.DecodeTimestamp), "A coded frame has an invalid timestamp");
                    FuzzAssert.True(double.IsFinite(frame.Duration) && frame.Duration >= 0, "A coded frame has an invalid duration");
                    FuzzAssert.True(parser.GeneratesTimestamps || (trackIds is not null && trackIds.Contains(frame.TrackId)), "A coded frame is not in a track of the initialization segment");
                }

                // As in the SourceBuffer, a parser that consumes nothing twice in a row is an append error (the loop would not end)
                var consumesInput = result.ByteCount > 0;
                if (!consumesInput && !madeProgress)
                    return;

                madeProgress = consumesInput;
                buffer.RemoveRange(0, result.ByteCount);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMediaContainerSeeds()
    {
        foreach (var seed in GetSeeds("media"))
        {
            yield return seed;
        }

        foreach (var (name, data) in CreateMediaSeeds())
        {
            yield return (name, data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMediaSegmentsSeeds()
    {
        // The seeds of the containers that have a byte stream format, after the byte that selects the type
        foreach (var seed in GetMediaContainerSeeds())
        {
            var index = MediaContainer.SniffContainer(seed.Data) switch
            {
                "mp4" => 0,
                "webm" => 1,
                "mp3" => 2,
                "aac" => 3,
                _ => -1,
            };

            if (index >= 0)
            {
                yield return (seed.Name, [(byte)index, .. seed.Data]);
            }

            // Media segments whose trun box has a sample count, but no field of the samples
            if (seed.Name.Contains("fragmented", StringComparison.Ordinal))
            {
                var moof = (byte[])[0, 0, 0, 0x34, .. "moof"u8, 0, 0, 0, 0x2C, .. "traf"u8, 0, 0, 0, 0x10, .. "tfhd"u8, 0, 2, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0x14, .. "trun"u8, 0, 0, 0, 0, 0, 0x10, 0, 0, 0, 0, 0, 8, .. "mdat"u8];
                yield return (seed.Name + "-many-samples", [(byte)index, .. seed.Data, .. moof, .. moof]);
            }
        }
    }

    /// <summary>
    /// Small media files of the containers that the test files of MediaTags do not cover (WebM, ADTS, fragmented MP4) or cover
    /// with large files (WAV).
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> CreateMediaSeeds()
    {
        // A WebM file whose VP8 key frames change the size of the video, with an Opus track, written by the muxer of MediaRecorder
        var writer = new WebMWriter([new WebMTrack(1, IsVideo: true, "V_VP8", Width: 64, Height: 48), new WebMTrack(2, IsVideo: false, "A_OPUS", SampleRate: 48000, Channels: 1)]);
        writer.WriteFrame(1, 0, isKeyFrame: true, [0x10, 0, 0, 0x9D, 0x01, 0x2A, 64, 0, 48, 0, 0, 0, 0, 0]);
        writer.WriteFrame(2, 0, isKeyFrame: true, [0xF8]);
        writer.WriteFrame(1, 1000, isKeyFrame: true, [0x10, 0, 0, 0x9D, 0x01, 0x2A, 32, 0, 24, 0, 0, 0, 0, 0]);
        writer.WriteFrame(2, 2000, isKeyFrame: true, [0xF8]);
        var webm = writer.TakeBytes();
        yield return ("generated.webm", webm);

        // The same file with clusters of known size: the Media Source Extensions do not support the clusters of unknown size
        yield return ("generated-sized-clusters.webm", SetClusterSizes(webm));

        // Fragmented MP4 files (an initialization segment and a media segment), clear and encrypted with cenc
        yield return ("generated-fragmented.mp4", CreateFragmentedMp4(encrypted: false));
        yield return ("generated-cenc.mp4", CreateFragmentedMp4(encrypted: true));

        // 100 ms of 16-bit mono PCM at 8 kHz
        yield return ("generated.wav", [.. "RIFF"u8, 0xC4, 0x06, 0, 0, .. "WAVEfmt "u8, 16, 0, 0, 0, 1, 0, 1, 0, 0x40, 0x1F, 0, 0, 0x80, 0x3E, 0, 0, 2, 0, 16, 0, .. "data"u8, 0xA0, 0x06, 0, 0, .. new byte[1600]]);

        // Two ADTS frames of 16 bytes (AAC-LC, 16 kHz, mono)
        byte[] adtsFrame = [0xFF, 0xF1, 0x60, 0x40, 0x02, 0x1F, 0xFC, .. new byte[9]];
        yield return ("generated.aac", [.. adtsFrame, .. adtsFrame]);

        // Segment indexes that declare more references than they have
        byte[] sidx = [0, 0, 0, 32, .. "sidx"u8, .. new byte[4], 0, 0, 0, 1, 0, 0, 0x03, 0xE8, .. new byte[10], 0xFF, 0xFF];
        yield return ("generated-sidx.mp4", [.. sidx, .. sidx, .. sidx]);

        // Two H.264 tracks whose chunks have the largest number of samples of one byte
        yield return ("generated-samples-per-chunk.mp4", CreateMp4WithLargeChunks(tracks: 2));
    }

    /// <summary>An MP4 file of H.264 tracks of 64x48 whose two chunks have 2^32-1 samples of one byte, at the offset 0.</summary>
    private static byte[] CreateMp4WithLargeChunks(int tracks)
    {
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
        return [.. Box("moov"u8, [.. mvhd, .. Enumerable.Range(0, tracks).SelectMany(_ => trak)]), .. Box("mdat"u8, new byte[256])];

        static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

        static byte[] Box(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload) => [.. BigEndian(8 + payload.Length), .. type, .. payload];

        static byte[] FullBox(ReadOnlySpan<byte> type, int versionAndFlags, ReadOnlySpan<byte> payload) => Box(type, [.. BigEndian(versionAndFlags), .. payload]);
    }

    /// <summary>Gives their size to the clusters of a WebM file written by <see cref="WebMWriter"/> (8 bytes, all the bits of the value set: each one ends at the next one).</summary>
    private static byte[] SetClusterSizes(byte[] webm)
    {
        byte[] result = [.. webm];
        ReadOnlySpan<byte> clusterHeader = [0x1F, 0x43, 0xB6, 0x75, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        var start = result.AsSpan().IndexOf(clusterHeader);
        while (start >= 0)
        {
            var next = result.AsSpan(start + clusterHeader.Length).IndexOf(clusterHeader);
            var end = next < 0 ? result.Length : start + clusterHeader.Length + next;
            BinaryPrimitives.WriteInt64BigEndian(result.AsSpan(start + 4), (1L << 56) + end - start - clusterHeader.Length);
            start = next < 0 ? -1 : end;
        }

        return result;
    }

    /// <summary>
    /// A fragmented MP4 file of an H.264 track of 64x48: the initialization segment (ftyp, moov with mvex), then a media
    /// segment (moof, mdat) of two samples. The encrypted file has an encv sample entry (sinf: frma, schm cenc, tenc with
    /// 8-byte initialization vectors), a pssh box, and the initialization vectors of the samples in a senc box.
    /// </summary>
    private static byte[] CreateFragmentedMp4(bool encrypted)
    {
        byte[] keyId = [0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF, 0xFE, 0xDC, 0xBA, 0x98, 0x76, 0x54, 0x32, 0x10];

        // VisualSampleEntry: reserved (6), data_reference_index, pre_defined and reserved (16), width, height, resolutions,
        // reserved, frame_count, compressorname (32), depth, pre_defined
        byte[] visualEntry = [0, 0, 0, 0, 0, 0, 0, 1, .. new byte[16], 0, 64, 0, 48, 0, 0x48, 0, 0, 0, 0x48, 0, 0, 0, 0, 0, 0, 0, 1, .. new byte[32], 0, 0x18, 0xFF, 0xFF];
        var avcC = Box("avcC"u8, [1, 0x42, 0xC0, 0x1E, 0xFF, 0xE0, 0]);
        var sampleEntry = encrypted
            ? Box("encv"u8, [.. visualEntry, .. avcC, .. Box("sinf"u8, [.. Box("frma"u8, "avc1"u8), .. FullBox("schm"u8, 0, [.. "cenc"u8, 0, 1, 0, 0]), .. Box("schi"u8, FullBox("tenc"u8, 0, [0, 0, 1, 8, .. keyId]))])])
            : Box("avc1"u8, [.. visualEntry, .. avcC]);

        // tkhd: times, track_ID, reserved, duration, reserved, layer, alternate_group, volume, reserved, matrix, width, height
        var trak = Box("trak"u8, [
            .. FullBox("tkhd"u8, 3, [.. new byte[8], 0, 0, 0, 1, .. new byte[60], 0, 64, 0, 0, 0, 48, 0, 0]),
            .. Box("mdia"u8, [
                .. FullBox("mdhd"u8, 0, [.. new byte[8], 0, 0, 0x03, 0xE8, 0, 0, 0, 0, 0x55, 0xC4, 0, 0]),
                .. FullBox("hdlr"u8, 0, [0, 0, 0, 0, .. "vide"u8, .. new byte[13]]),
                .. Box("minf"u8, Box("stbl"u8, FullBox("stsd"u8, 0, [0, 0, 0, 1, .. sampleEntry]))),
            ]),
        ]);

        // mvhd: times, timescale (1000), duration, rate, volume, reserved, matrix, pre_defined, next_track_ID; trex: the
        // defaults of the samples of the track (duration: 33 ms, flags: non-sync)
        var mvhd = FullBox("mvhd"u8, 0, [.. new byte[8], 0, 0, 0x03, 0xE8, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, .. new byte[70], 0, 0, 0, 2]);
        var mvex = Box("mvex"u8, FullBox("trex"u8, 0, [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 33, 0, 0, 0, 0, 0, 1, 0, 0]));
        byte[] pssh = encrypted ? FullBox("pssh"u8, 0x01000000, [0x10, 0x77, 0xEF, 0xEC, 0xC0, 0xB2, 0x4D, 0x02, 0xAC, 0xE3, 0x3C, 0x1E, 0x52, 0xE2, 0xFB, 0x4B, 0, 0, 0, 1, .. keyId, 0, 0, 0, 0]) : [];
        byte[] initialization = [.. Box("ftyp"u8, [.. "isom"u8, 0, 0, 2, 0, .. "isomiso6avc1"u8]), .. Box("moov"u8, [.. mvhd, .. trak, .. mvex, .. pssh])];

        // The media segment: the offset of the data of the samples is relative to the moof box (default-base-is-moof)
        var moof = CreateMovieFragment(dataOffset: 0);
        moof = CreateMovieFragment(dataOffset: moof.Length + 8);
        return [.. initialization, .. moof, .. Box("mdat"u8, [0, 0, 0, 1, 0x65, 0, 0, 1, 0x41, 0])];

        byte[] CreateMovieFragment(int dataOffset)
        {
            // trun: sample_count, data_offset (0x1), first_sample_flags (0x4: a sync sample), then the sample sizes (0x200)
            byte[] senc = encrypted ? FullBox("senc"u8, 0, [0, 0, 0, 2, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16]) : [];
            var traf = Box("traf"u8, [
                .. FullBox("tfhd"u8, 0x020000, [0, 0, 0, 1]),
                .. FullBox("tfdt"u8, 0x01000000, new byte[8]),
                .. FullBox("trun"u8, 0x000205, [0, 0, 0, 2, .. BigEndian(dataOffset), 0, 0, 0, 0, 0, 0, 0, 5, 0, 0, 0, 5]),
                .. senc,
            ]);
            return Box("moof"u8, [.. FullBox("mfhd"u8, 0, [0, 0, 0, 1]), .. traf]);
        }

        static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

        static byte[] Box(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload) => [.. BigEndian(8 + payload.Length), .. type, .. payload];

        // A full box: the version (high byte) and the flags (24 bits), then the payload
        static byte[] FullBox(ReadOnlySpan<byte> type, int versionAndFlags, ReadOnlySpan<byte> payload) => Box(type, [.. BigEndian(versionAndFlags), .. payload]);
    }
}
