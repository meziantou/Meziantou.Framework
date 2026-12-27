namespace Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;

/// <summary>A track of a <see cref="MediaDemuxer"/>: what a decoder of WebCodecs needs to decode its packets.</summary>
/// <param name="Id">The identifier of the track in the container.</param>
/// <param name="IsVideo">Whether the track is a video track.</param>
/// <param name="Codec">The codec string of the WebCodecs codec registry, or an empty string when the codec is not supported (the packets of the track are not read).</param>
/// <param name="Description">The <c>description</c> of the decoder configuration, or null.</param>
internal sealed record MediaDemuxedTrack(long Id, bool IsVideo, string Codec, byte[]? Description)
{
    public int CodedWidth { get; init; }

    public int CodedHeight { get; init; }

    public int SampleRate { get; init; }

    public int ChannelCount { get; init; }

    /// <summary>Gets the duration of the track in microseconds, or null when the container does not give it.</summary>
    public long? Duration { get; init; }
}

/// <summary>A packet (an encoded chunk of WebCodecs) of a track.</summary>
/// <param name="TrackId">The identifier of the track.</param>
/// <param name="Timestamp">The presentation timestamp in microseconds.</param>
/// <param name="Duration">The duration in microseconds, 0 when unknown.</param>
/// <param name="IsKey">Whether the packet can be decoded without the previous packets.</param>
/// <param name="Data">The bytes of the packet.</param>
internal readonly record struct MediaDemuxedPacket(long TrackId, long Timestamp, long Duration, bool IsKey, ReadOnlyMemory<byte> Data);

internal enum MediaDemuxerReadStatus
{
    /// <summary>A packet was read.</summary>
    Packet,

    /// <summary>The next packet is not downloaded yet.</summary>
    NeedMoreData,

    /// <summary>There are no more packets.</summary>
    EndOfStream,

    /// <summary>The resource is invalid from the next packet on (<see cref="MediaDemuxer.Error"/>): the packets read before are valid.</summary>
    Error,
}

/// <summary>
/// Reads the packets of the tracks of a media resource (MP4, WebM, Ogg, MP3, ADTS, FLAC, WAV) for the decoders of
/// WebCodecs. The resource is downloaded progressively: <see cref="Update"/> gives the bytes received from the start of the
/// resource, and the demuxer reads what it can. The demuxer indexes the packets of each track in the order of the file; the read
/// position moves on with <see cref="TryReadPacket"/> and <see cref="Seek"/>.
/// </summary>
/// <remarks>The demuxers read untrusted bytes: an invalid resource stops the demuxer (<see cref="Error"/>), never with an exception other than <see cref="InvalidDataException"/> inside the implementations.</remarks>
internal abstract class MediaDemuxer
{
    /// <summary>The maximum number of packets indexed: the larger resources are rejected.</summary>
    public const int MaxPackets = 1 << 22;

    /// <summary>The maximum number of tracks.</summary>
    public const int MaxTracks = 64;

    private readonly List<MediaDemuxedTrack> _tracks = [];
    private readonly List<Entry> _entries = [];
    private readonly Dictionary<long, AvailablePackets> _availablePackets = [];
    private long _chargedSamples;
    private int _cursor;

    /// <summary>Gets the bytes received from the start of the resource.</summary>
    protected ReadOnlyMemory<byte> Content { get; private set; }

    /// <summary>Gets a value indicating whether <see cref="Content"/> has the whole resource.</summary>
    protected bool IsContentComplete { get; private set; }

    /// <summary>Gets the tracks, empty until the headers of the resource are read.</summary>
    public IReadOnlyList<MediaDemuxedTrack> Tracks => _tracks;

    /// <summary>Gets the number of packets indexed so far.</summary>
    internal int IndexedPacketCount => _entries.Count;

    /// <summary>Gets a value indicating whether the headers are read: <see cref="Tracks"/> has all the tracks.</summary>
    public bool HasTracks { get; protected set; }

    /// <summary>Gets a value indicating whether every packet of the resource is indexed.</summary>
    public bool IsIndexComplete { get; protected set; }

    /// <summary>Gets the error that stopped the demuxer, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Gets the duration of the resource in microseconds, or null when unknown.</summary>
    public long? Duration { get; protected set; }

    /// <summary>Gets the name of the container (<c>mp4</c>, <c>webm</c>, <c>ogg</c>, <c>mp3</c>, <c>aac</c>, <c>flac</c>, <c>wav</c>).</summary>
    public abstract string Container { get; }

    /// <summary>Gets the number of indexed packets.</summary>
    internal int PacketCount => _entries.Count;

    /// <summary>Recognizes the container of a resource from its first bytes.</summary>
    /// <returns>The name of the container, or null when the bytes are not enough or not recognized.</returns>
    public static string? Sniff(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && (data.Slice(4, 4).SequenceEqual("ftyp"u8) || data.Slice(4, 4).SequenceEqual("moov"u8) || data.Slice(4, 4).SequenceEqual("styp"u8) || data.Slice(4, 4).SequenceEqual("free"u8) || data.Slice(4, 4).SequenceEqual("mdat"u8)))
            return "mp4";

        if (data.Length >= 4 && data[0] == 0x1A && data[1] == 0x45 && data[2] == 0xDF && data[3] == 0xA3)
            return "webm";

        if (data.Length >= 4 && data[..4].SequenceEqual("OggS"u8))
            return "ogg";

        if (data.Length >= 4 && data[..4].SequenceEqual("fLaC"u8))
            return "flac";

        if (data.Length >= 12 && (data[..4].SequenceEqual("RIFF"u8) || data[..4].SequenceEqual("RF64"u8)) && data.Slice(8, 4).SequenceEqual("WAVE"u8))
            return "wav";

        if (data.Length >= 3 && data[..3].SequenceEqual("ID3"u8))
            return AudioStreamDemuxer.SniffAfterId3(data);

        return AudioStreamDemuxer.SniffFrames(data);
    }

    /// <summary>Creates the demuxer of a resource.</summary>
    /// <returns>The demuxer, or null when the container is not recognized.</returns>
    public static MediaDemuxer? Create(ReadOnlyMemory<byte> content, bool isComplete)
    {
        MediaDemuxer? demuxer = Sniff(content.Span) switch
        {
            "mp4" => new Mp4Demuxer(),
            "webm" => new MatroskaDemuxer(),
            "ogg" => new OggDemuxer(),
            "mp3" => new AudioStreamDemuxer(AudioStreamFormat.MpegAudio),
            "aac" => new AudioStreamDemuxer(AudioStreamFormat.Adts),
            "flac" => new AudioStreamDemuxer(AudioStreamFormat.Flac),
            "wav" => new AudioStreamDemuxer(AudioStreamFormat.Wav),
            _ => null,
        };
        demuxer?.Update(content, isComplete);
        return demuxer;
    }

    /// <summary>Gives the bytes received from the start of the resource (the previous ones and the new ones), and reads them.</summary>
    public void Update(ReadOnlyMemory<byte> content, bool isComplete)
    {
        if (content.Length < Content.Length)
            throw new ArgumentException("The content cannot shrink", nameof(content));

        Content = content;
        IsContentComplete = isComplete;
        if (Error is not null || IsIndexComplete)
            return;

        try
        {
            Parse();
            if (IsContentComplete && !IsIndexComplete)
            {
                // The resource ends: what is indexed is what there is
                HasTracks |= _tracks.Count > 0;
                IsIndexComplete = true;
            }
        }
        catch (InvalidDataException exception)
        {
            Fail(exception.Message);
        }
    }

    /// <summary>Reads the next packet of a track with a supported codec.</summary>
    public MediaDemuxerReadStatus TryReadPacket(out MediaDemuxedPacket packet) => TryReadTrackPacket(ref _cursor, trackId: null, out packet);

    /// <summary>Creates a reader of the packets of one track, with its own read position.</summary>
    public MediaDemuxerTrackReader CreateTrackReader(long trackId) => new(this, trackId);

    internal MediaDemuxerReadStatus TryReadTrackPacket(ref int cursor, long? trackId, out MediaDemuxedPacket packet)
    {
        while (cursor < _entries.Count)
        {
            var entry = _entries[cursor];
            if (trackId is { } id && entry.TrackId != id)
            {
                cursor++;
                continue;
            }

            if (entry.Data is null && entry.Offset + entry.Size > Content.Length)
            {
                packet = default;
                return IsContentComplete ? MediaDemuxerReadStatus.EndOfStream : MediaDemuxerReadStatus.NeedMoreData;
            }

            cursor++;
            var data = entry.Data ?? Content.Slice((int)entry.Offset, entry.Size);
            packet = new MediaDemuxedPacket(entry.TrackId, entry.Timestamp, entry.Duration, entry.IsKey, data);
            return MediaDemuxerReadStatus.Packet;
        }

        packet = default;
        if (Error is not null)
            return MediaDemuxerReadStatus.Error;

        return IsIndexComplete ? MediaDemuxerReadStatus.EndOfStream : MediaDemuxerReadStatus.NeedMoreData;
    }

    /// <summary>
    /// Returns the end of the packets of a track that can be read now, in microseconds: the end of the packets indexed in
    /// order until the first one whose bytes are not downloaded yet.
    /// </summary>
    internal long GetAvailableEnd(long trackId)
    {
        // The packets are read once: the bytes received later follow the ones of the previous calls
        var (index, end, previousTimestamp) = _availablePackets.GetValueOrDefault(trackId);
        for (; index < _entries.Count; index++)
        {
            var entry = _entries[index];
            if (entry.TrackId != trackId)
                continue;

            if (entry.Data is null && entry.Offset + entry.Size > Content.Length)
                break;

            // A packet without duration (the blocks of WebM) lasts until the next one: its duration is estimated from the previous one
            var duration = entry.Duration > 0 ? entry.Duration : Math.Max(0, entry.Timestamp - (previousTimestamp ?? entry.Timestamp));
            end = Math.Max(end, entry.Timestamp + duration);
            previousTimestamp = entry.Timestamp;
        }

        _availablePackets[trackId] = new AvailablePackets(index, end, previousTimestamp);
        return end;
    }

    /// <summary>
    /// Moves the read position so that every track restarts at its last key packet at or before a time: the packets that
    /// precede the time must be decoded and dropped.
    /// </summary>
    /// <returns>False when the packets of the time are not indexed yet.</returns>
    public bool Seek(long timestamp) => SeekTrack(ref _cursor, trackId: null, timestamp);

    internal bool SeekTrack(ref int cursor, long? trackId, long timestamp)
    {
        if (!HasTracks)
            return false;

        var target = int.MaxValue;
        foreach (var track in _tracks)
        {
            if (track.Codec.Length == 0 || (trackId is { } id && track.Id != id))
                continue;

            var keyIndex = -1;
            var hasLaterPacket = false;
            for (var i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry.TrackId != track.Id)
                    continue;

                if (entry.Timestamp > timestamp)
                {
                    hasLaterPacket = true;
                    continue;
                }

                // The first of the key packets of a time (the frames of a lace without duration share the time of their block)
                if (entry.IsKey && (keyIndex < 0 || _entries[keyIndex].Timestamp != entry.Timestamp))
                {
                    keyIndex = i;
                }
            }

            if (!hasLaterPacket && !IsIndexComplete)
                return false;

            if (keyIndex < 0)
            {
                // The time precedes the first packet: the first key packet
                keyIndex = _entries.FindIndex(entry => entry.TrackId == track.Id && entry.IsKey);
            }

            if (keyIndex >= 0)
            {
                target = Math.Min(target, keyIndex);
            }
        }

        cursor = target == int.MaxValue ? _entries.Count : target;
        return true;
    }

    /// <summary>Reads what <see cref="Content"/> holds past what was read before.</summary>
    /// <exception cref="InvalidDataException">The resource is invalid.</exception>
    protected abstract void Parse();

    protected void AddTrack(MediaDemuxedTrack track)
    {
        if (_tracks.Count >= MaxTracks)
            throw new InvalidDataException("The resource has too many tracks");

        _tracks.Add(track);
    }

    protected void ReplaceTrack(int index, MediaDemuxedTrack track) => _tracks[index] = track;

    protected MediaDemuxedTrack? FindTrack(long id) => _tracks.Find(track => track.Id == id);

    /// <summary>Indexes a packet whose bytes are in <see cref="Content"/>.</summary>
    protected void AddPacket(long trackId, long offset, int size, long timestamp, long duration, bool isKey)
    {
        if (offset < 0 || size < 0)
            throw new InvalidDataException("A packet has an invalid position");

        AddEntry(new Entry(trackId, offset, size, timestamp, duration, isKey, Data: null));
    }

    /// <summary>Indexes a packet whose bytes are not contiguous in the resource.</summary>
    protected void AddPacket(long trackId, ReadOnlyMemory<byte> data, long timestamp, long duration, bool isKey) => AddEntry(new Entry(trackId, 0, data.Length, timestamp, duration, isKey, data));

    /// <summary>Sorts the indexed packets by position in the file (the tables of an MP4 file list the packets track by track).</summary>
    protected void SortPacketsByOffset(int startIndex)
    {
        var count = _entries.Count - startIndex;
        if (count > 1)
        {
            _entries.Sort(startIndex, count, Comparer<Entry>.Create(static (left, right) => left.Offset.CompareTo(right.Offset)));
        }
    }

    /// <summary>
    /// Counts the samples that a table of the resource describes, before they are expanded, the samples of the tracks that
    /// are not decoded included: the resource cannot make the demuxer work for more than <see cref="MaxPackets"/> samples.
    /// </summary>
    protected void ChargeSamples(long count)
    {
        _chargedSamples += count;
        if (count < 0 || _chargedSamples > MaxPackets)
            throw new InvalidDataException("The resource has too many packets");
    }

    private void AddEntry(Entry entry)
    {
        if (_entries.Count >= MaxPackets)
            throw new InvalidDataException("The resource has too many packets");

        if (FindTrack(entry.TrackId) is not { Codec.Length: > 0 })
            return;

        _entries.Add(entry);
    }

    private void Fail(string message)
    {
        Error = message;
        IsIndexComplete = true;
        HasTracks |= _tracks.Count > 0;
    }

    /// <summary>The packets of a track whose bytes are received: the index of the first packet that is not read yet, the end of the packets and the timestamp of the last one.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct AvailablePackets(int Index, long End, long? LastTimestamp);

    private readonly record struct Entry(long TrackId, long Offset, int Size, long Timestamp, long Duration, bool IsKey, ReadOnlyMemory<byte>? Data);
}

/// <summary>Reads the packets of one track of a <see cref="MediaDemuxer"/>, with its own read position.</summary>
internal sealed class MediaDemuxerTrackReader(MediaDemuxer demuxer, long trackId)
{
    private int _cursor;

    public long TrackId => trackId;

    /// <summary>Gets the reason why the resource is invalid, or null.</summary>
    public string? Error => demuxer.Error;

    public MediaDemuxerReadStatus TryReadPacket(out MediaDemuxedPacket packet) => demuxer.TryReadTrackPacket(ref _cursor, trackId, out packet);

    /// <summary>Moves the read position to the last key packet of the track at or before a time.</summary>
    /// <returns>False when the packets of the time are not indexed yet.</returns>
    public bool Seek(long timestamp) => demuxer.SeekTrack(ref _cursor, trackId, timestamp);
}
