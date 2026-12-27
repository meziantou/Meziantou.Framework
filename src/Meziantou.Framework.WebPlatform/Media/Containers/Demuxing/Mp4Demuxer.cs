using System.Buffers.Binary;

namespace Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;

/// <summary>
/// The demuxer of the ISO base media files (ISO/IEC 14496-12): MP4, M4A, MOV, and the fragmented files. The sample tables
/// of the <c>moov</c> box index the packets of a regular file; the <c>moof</c> boxes index the packets of a fragmented
/// file as they arrive. The timestamps apply the first edit of the edit lists.
/// </summary>
internal sealed class Mp4Demuxer : MediaDemuxer
{
    /// <summary>The number of samples of the same size indexed whatever the length of the content received.</summary>
    private const int MinIndexedSamples = 4096;

    private readonly Dictionary<uint, TrackState> _states = [];
    private long _position;
    private uint _movieTimescale = 1000;
    private bool _hasMovie;

    // The tracks whose samples are not all indexed yet, and the content that the movie fragment at the position needs
    private readonly List<PendingSamples> _pendingSamples = [];
    private ulong _neededLength;

    public override string Container => "mp4";

    protected override void Parse()
    {
        var data = Content.Span;
        IndexPendingSamples(data);
        if (!IsContentComplete && (ulong)data.Length < _neededLength)
            return;

        while (_position <= data.Length - 8)
        {
            var header = ReadBoxHeader(data, _position, data.Length);
            if (header is null)
            {
                if (!IsContentComplete)
                    return;

                throw new InvalidDataException("A box is invalid");
            }

            var (type, headerLength, size) = header.Value;
            // A 64-bit size can exceed what the position can add: the box then ends past any data
            var end = size == 0 ? (IsContentComplete ? data.Length : long.MaxValue) : (size > long.MaxValue - _position ? long.MaxValue : _position + size);
            if (type is "mdat" or "free" or "skip" or "wide" or "udta" or "uuid" or "sidx" or "styp" or "ftyp" or "pdin" or "emsg" or "prft" or "mfra")
            {
                if (size == 0)
                {
                    // The data extends to the end of the file
                    _position = IsContentComplete ? data.Length : _position;
                    break;
                }

                _position = end;
                continue;
            }

            if (end > data.Length)
                return;

            var content = data[(int)(_position + headerLength)..(int)end];
            switch (type)
            {
                case "moov":
                    if (!_hasMovie)
                    {
                        ParseMovie(content);
                    }

                    break;

                case "moof":
                    if (_hasMovie)
                    {
                        if (!IsContentComplete)
                        {
                            // The samples of the fragment follow the ones of the movie
                            if (_pendingSamples.Count > 0)
                                return;

                            _neededLength = GetTrackRunsLength(content);
                            if ((ulong)data.Length < _neededLength)
                                return;
                        }

                        ParseMovieFragment(content, _position);
                    }

                    break;
            }

            _position = end;
        }

        if (IsContentComplete && _position >= data.Length)
        {
            HasTracks |= _hasMovie;
            IsIndexComplete = true;
        }
    }

    private static (string Type, int HeaderLength, long Size)? ReadBoxHeader(ReadOnlySpan<byte> data, long position, int limit)
    {
        if (position < 0 || position > limit - 8)
            return null;

        var span = data[(int)position..limit];
        long size = BinaryPrimitives.ReadUInt32BigEndian(span);
        var type = System.Text.Encoding.Latin1.GetString(span.Slice(4, 4));
        var headerLength = 8;
        if (size == 1)
        {
            if (span.Length < 16)
                return null;

            var largeSize = BinaryPrimitives.ReadUInt64BigEndian(span[8..]);
            if (largeSize > long.MaxValue)
                return null;

            size = (long)largeSize;
            headerLength = 16;
        }

        if (size != 0 && size < headerLength)
            return null;

        return (type, headerLength, size);
    }

    /// <summary>Enumerates the child boxes of a box: their type and their content.</summary>
    private static List<(string Type, int Offset, int Length)> ReadChildren(ReadOnlySpan<byte> content)
    {
        var result = new List<(string, int, int)>();
        var position = 0;
        while (position + 8 <= content.Length)
        {
            if (ReadBoxHeader(content, position, content.Length) is not { } header)
                break;

            var size = header.Size == 0 ? content.Length - position : header.Size;
            if (size > content.Length - position)
                break;

            result.Add((header.Type, position + header.HeaderLength, (int)size - header.HeaderLength));
            position += (int)size;
        }

        return result;
    }

    private static ReadOnlySpan<byte> FindChild(ReadOnlySpan<byte> content, string type)
    {
        foreach (var child in ReadChildren(content))
        {
            if (child.Type == type)
                return content.Slice(child.Offset, child.Length);
        }

        return default;
    }

    private void ParseMovie(ReadOnlySpan<byte> movie)
    {
        var header = FindChild(movie, "mvhd");
        if (header.Length >= 24)
        {
            _movieTimescale = BinaryPrimitives.ReadUInt32BigEndian(header[(header[0] == 1 ? 20 : 12)..]);
            if (_movieTimescale == 0)
            {
                _movieTimescale = 1000;
            }
        }

        var extends = FindChild(movie, "mvex");
        var firstEntry = PacketCount;
        foreach (var child in ReadChildren(movie))
        {
            if (child.Type == "trak")
            {
                ParseTrack(movie.Slice(child.Offset, child.Length));
            }
        }

        if (!extends.IsEmpty)
        {
            foreach (var child in ReadChildren(extends))
            {
                var box = extends.Slice(child.Offset, child.Length);
                if (child.Type == "trex" && box.Length >= 24 && _states.TryGetValue(BinaryPrimitives.ReadUInt32BigEndian(box[4..]), out var state))
                {
                    state.DefaultDuration = BinaryPrimitives.ReadUInt32BigEndian(box[12..]);
                    state.DefaultSize = BinaryPrimitives.ReadUInt32BigEndian(box[16..]);
                    state.DefaultFlags = BinaryPrimitives.ReadUInt32BigEndian(box[20..]);
                }
            }
        }

        SortPacketsByOffset(firstEntry);
        _hasMovie = true;
        HasTracks = true;
        long? duration = null;
        foreach (var track in Tracks)
        {
            if (track.Duration is { } trackDuration && trackDuration > (duration ?? 0))
            {
                duration = trackDuration;
            }
        }

        Duration = duration;
    }

    private void ParseTrack(ReadOnlySpan<byte> track)
    {
        var trackHeader = FindChild(track, "tkhd");
        var media = FindChild(track, "mdia");
        if (trackHeader.Length < 24 || media.IsEmpty)
            return;

        var trackId = BinaryPrimitives.ReadUInt32BigEndian(trackHeader[(trackHeader[0] == 1 ? 20 : 12)..]);
        var mediaHeader = FindChild(media, "mdhd");
        var handler = FindChild(media, "hdlr");
        var sampleTable = FindChild(FindChild(media, "minf"), "stbl");
        if (mediaHeader.Length < 24 || handler.Length < 12 || sampleTable.IsEmpty || _states.ContainsKey(trackId))
            return;

        var handlerType = handler.Slice(8, 4);
        var isVideo = handlerType.SequenceEqual("vide"u8);
        if (!isVideo && !handlerType.SequenceEqual("soun"u8))
            return;

        var timescale = BinaryPrimitives.ReadUInt32BigEndian(mediaHeader[(mediaHeader[0] == 1 ? 20 : 12)..]);
        if (timescale == 0)
            throw new InvalidDataException("A track has no timescale");

        var mediaDuration = mediaHeader[0] == 1 ? (mediaHeader.Length >= 32 ? BinaryPrimitives.ReadUInt64BigEndian(mediaHeader[24..]) : 0) : BinaryPrimitives.ReadUInt32BigEndian(mediaHeader[16..]);
        var state = new TrackState(trackId, timescale);
        ReadEditList(FindChild(FindChild(track, "edts"), "elst"), state);

        var trackInfo = ParseSampleDescription(FindChild(sampleTable, "stsd"), trackId, isVideo);
        if (trackInfo is null)
            return;

        var durationValue = mediaDuration is > 0 and < long.MaxValue ? ToMicroseconds((long)mediaDuration - state.MediaTime, timescale) + state.EmptyDuration : (long?)null;
        AddTrack(trackInfo with { Duration = durationValue });
        _states[trackId] = state;
        IndexSamples(sampleTable, state);
    }

    private void ReadEditList(ReadOnlySpan<byte> editList, TrackState state)
    {
        if (editList.Length < 8)
            return;

        var version = editList[0];
        var count = BinaryPrimitives.ReadUInt32BigEndian(editList[4..]);
        var entrySize = version == 1 ? 20 : 12;
        var position = 8;
        for (var i = 0; i < count && position + entrySize <= editList.Length; i++, position += entrySize)
        {
            long segmentDuration = version == 1 ? (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(editList[position..]), long.MaxValue / 2) : BinaryPrimitives.ReadUInt32BigEndian(editList[position..]);
            long mediaTime = version == 1 ? BinaryPrimitives.ReadInt64BigEndian(editList[(position + 8)..]) : BinaryPrimitives.ReadInt32BigEndian(editList[(position + 4)..]);
            if (mediaTime == -1)
            {
                // An empty edit delays the media
                state.EmptyDuration += ToMicroseconds(segmentDuration, _movieTimescale);
                continue;
            }

            state.MediaTime = Math.Max(0, mediaTime);
            break;
        }
    }

    private static MediaDemuxedTrack? ParseSampleDescription(ReadOnlySpan<byte> sampleDescription, uint trackId, bool isVideo)
    {
        if (sampleDescription.Length < 16)
            return null;

        // The first sample entry: the other ones (a change of configuration) are not supported
        var entries = ReadChildren(sampleDescription[8..]);
        if (entries.Count == 0)
            return null;

        var (type, offset, length) = entries[0];
        var entry = sampleDescription.Slice(8 + offset, length);
        if (isVideo)
        {
            if (entry.Length < 78)
                return null;

            var width = BinaryPrimitives.ReadUInt16BigEndian(entry[24..]);
            var height = BinaryPrimitives.ReadUInt16BigEndian(entry[26..]);
            var boxes = entry[78..];
            string? codec = null;
            byte[]? description = null;
            switch (type)
            {
                case "avc1" or "avc3":
                    var avcC = FindChild(boxes, "avcC");
                    codec = CodecConfigurations.Avc(type, avcC);
                    description = avcC.ToArray();
                    break;

                case "hvc1" or "hev1":
                    var hvcC = FindChild(boxes, "hvcC");
                    codec = CodecConfigurations.Hevc(type, hvcC);
                    description = hvcC.ToArray();
                    break;

                case "vp09":
                    codec = CodecConfigurations.Vp9(FindChild(boxes, "vpcC"));
                    break;

                case "vp08":
                    codec = "vp8";
                    break;

                case "av01":
                    var av1C = FindChild(boxes, "av1C");
                    codec = CodecConfigurations.Av1(av1C);
                    description = av1C.IsEmpty ? null : av1C.ToArray();
                    break;
            }

            return new MediaDemuxedTrack(trackId, IsVideo: true, codec ?? "", codec is null ? null : description) { CodedWidth = width, CodedHeight = height };
        }
        else
        {
            if (entry.Length < 28)
                return null;

            var version = BinaryPrimitives.ReadUInt16BigEndian(entry[8..]);
            var channels = BinaryPrimitives.ReadUInt16BigEndian(entry[16..]);
            var sampleSize = BinaryPrimitives.ReadUInt16BigEndian(entry[18..]);
            var sampleRate = (int)(BinaryPrimitives.ReadUInt32BigEndian(entry[24..]) >> 16);
            var boxStart = version switch
            {
                1 => 44,
                2 => 64,
                _ => 28,
            };
            var boxes = entry.Length >= boxStart ? entry[boxStart..] : default;
            string? codec = null;
            byte[]? description = null;
            switch (type)
            {
                case "mp4a":
                    var esds = FindChild(boxes, "esds");
                    var decoderConfig = ReadEsDescriptor(esds);
                    if (decoderConfig is { ObjectType: 0x69 or 0x6B })
                    {
                        codec = "mp3";
                    }
                    else if (decoderConfig is { ObjectType: 0x40 or 0x66 or 0x67 or 0x68, Config: { Length: >= 2 } config })
                    {
                        codec = CodecConfigurations.Aac(config);
                        description = config;
                        var (configRate, configChannels) = CodecConfigurations.ReadAudioSpecificConfig(config);
                        sampleRate = configRate > 0 ? configRate : sampleRate;
                        channels = configChannels > 0 ? (ushort)configChannels : channels;
                    }

                    break;

                case ".mp3":
                    codec = "mp3";
                    break;

                case "Opus":
                    description = CodecConfigurations.OpusHeadFromDops(FindChild(boxes, "dOps"));
                    codec = description is null ? null : "opus";
                    sampleRate = 48000;
                    break;

                case "fLaC":
                    var dfLa = FindChild(boxes, "dfLa");
                    if (dfLa.Length >= 4 + 4 + 34)
                    {
                        // The metadata blocks follow the version and the flags
                        description = [.. "fLaC"u8, .. dfLa[4..]];
                        codec = "flac";
                        (sampleRate, var flacChannels, _) = CodecConfigurations.ReadFlacStreamInfo(dfLa[8..]);
                        channels = (ushort)flacChannels;
                    }

                    break;

                case "ulaw":
                    codec = "ulaw";
                    break;

                case "alaw":
                    codec = "alaw";
                    break;

                case "sowt":
                    codec = sampleSize == 16 ? "pcm-s16" : null;
                    break;
            }

            return new MediaDemuxedTrack(trackId, IsVideo: false, codec ?? "", codec is null ? null : description) { SampleRate = sampleRate, ChannelCount = channels };
        }
    }

    private static (int ObjectType, byte[]? Config)? ReadEsDescriptor(ReadOnlySpan<byte> esds)
    {
        // The version and the flags, then the descriptors of ISO/IEC 14496-1
        if (esds.Length < 4)
            return null;

        var data = esds[4..];
        var position = 0;
        int objectType = -1;
        while (position < data.Length)
        {
            var tag = data[position++];
            var length = 0;
            for (var i = 0; i < 4 && position < data.Length; i++)
            {
                var value = data[position++];
                length = (length << 7) | (value & 0x7F);
                if ((value & 0x80) == 0)
                    break;
            }

            switch (tag)
            {
                case 0x03:
                    // ES_ID, then the flags
                    if (position + 3 > data.Length)
                        return null;

                    var flags = data[position + 2];
                    position += 3;
                    if ((flags & 0x80) != 0)
                    {
                        position += 2;
                    }

                    if ((flags & 0x40) != 0 && position < data.Length)
                    {
                        position += 1 + data[position];
                    }

                    if ((flags & 0x20) != 0)
                    {
                        position += 2;
                    }

                    continue;

                case 0x04:
                    if (position + 13 > data.Length)
                        return null;

                    objectType = data[position];
                    position += 13;
                    continue;

                case 0x05:
                    if (length > data.Length - position)
                        return null;

                    return (objectType, data.Slice(position, length).ToArray());

                default:
                    position += length;
                    continue;
            }
        }

        return objectType >= 0 ? (objectType, null) : null;
    }

    /// <summary>Indexes the samples of the tracks whose samples have more bytes than the content received when they were last indexed.</summary>
    private void IndexPendingSamples(ReadOnlySpan<byte> data)
    {
        if (_pendingSamples.Count == 0)
            return;

        var firstEntry = PacketCount;
        for (var i = _pendingSamples.Count - 1; i >= 0; i--)
        {
            var pending = _pendingSamples[i];
            var received = data.Length / pending.SampleSize;
            if (received > pending.State.IndexedSamples)
            {
                IndexSamples(data.Slice(pending.TableOffset, pending.TableLength), pending.State);
            }

            // A resource that ends before the samples that its table describes has the packets of the samples it holds
            if (IsContentComplete || pending.State.IndexedSamples == pending.SampleCount)
            {
                _pendingSamples.RemoveAt(i);
            }
        }

        SortPacketsByOffset(firstEntry);
    }

    /// <summary>
    /// Indexes the samples of a track from its tables. A few bytes can describe millions of samples of the same size: while
    /// the resource is not complete, only about twice the samples that its content can hold are indexed, and the next ones when
    /// more content is received (<see cref="IndexPendingSamples"/>), so that the memory follows the size of the resource.
    /// </summary>
    private void IndexSamples(ReadOnlySpan<byte> sampleTable, TrackState state)
    {
        var sizes = FindChild(sampleTable, "stsz");
        var compactSizes = FindChild(sampleTable, "stz2");
        var chunkOffsets = FindChild(sampleTable, "stco");
        var largeChunkOffsets = FindChild(sampleTable, "co64");
        var samplesPerChunk = FindChild(sampleTable, "stsc");
        var timeToSample = FindChild(sampleTable, "stts");
        var compositionOffsets = FindChild(sampleTable, "ctts");
        var syncSamples = FindChild(sampleTable, "stss");

        // A fragmented file has empty tables
        var sampleCount = sizes.Length >= 12 ? BinaryPrimitives.ReadUInt32BigEndian(sizes[8..]) : compactSizes.Length >= 12 ? BinaryPrimitives.ReadUInt32BigEndian(compactSizes[8..]) : 0;
        if (sampleCount == 0)
            return;

        if (sampleCount > MaxPackets)
            throw new InvalidDataException("A track has too many samples");

        // The tables must describe the samples they claim before they are expanded: the sizes, or their bytes in the file
        var count = (int)sampleCount;
        var constantSize = sizes.Length >= 12 ? BinaryPrimitives.ReadUInt32BigEndian(sizes[4..]) : 0;
        if (constantSize != 0)
        {
            var isPending = state.IndexedSamples > 0;
            if ((long)constantSize * count > Content.Length)
            {
                if (IsContentComplete && !isPending)
                    throw new InvalidDataException("The sample sizes are truncated");

                var received = Content.Length / constantSize;
                count = (int)Math.Min(count, IsContentComplete ? Math.Max(received, state.IndexedSamples) : Math.Max(received * 2, MinIndexedSamples));
            }

            if (count < sampleCount && !isPending && Content.Span.Overlaps(sampleTable, out var tableOffset))
            {
                _pendingSamples.Add(new PendingSamples(state, tableOffset, sampleTable.Length, constantSize, (int)sampleCount));
            }
        }
        else if (sizes.Length >= 12)
        {
            if (12 + (4L * count) > sizes.Length)
                throw new InvalidDataException("The sample sizes are truncated");
        }
        else if (compactSizes.Length < 12 || 12 + (((long)count * compactSizes[7]) + 7) / 8 > compactSizes.Length)
        {
            throw new InvalidDataException("The sample sizes are truncated");
        }

        ChargeSamples(count - state.IndexedSamples);
        var sampleSizes = new int[count];
        if (sizes.Length >= 12)
        {
            for (var i = 0; i < count; i++)
            {
                var size = constantSize != 0 ? constantSize : (12 + (4 * i) + 4 <= sizes.Length ? BinaryPrimitives.ReadUInt32BigEndian(sizes[(12 + (4 * i))..]) : throw new InvalidDataException("The sample sizes are truncated"));
                sampleSizes[i] = size <= int.MaxValue ? (int)size : throw new InvalidDataException("A sample is too large");
            }
        }
        else
        {
            var fieldSize = compactSizes[7];
            for (var i = 0; i < count; i++)
            {
                sampleSizes[i] = fieldSize switch
                {
                    4 => 12 + (i / 2) < compactSizes.Length ? (i % 2 == 0 ? compactSizes[12 + (i / 2)] >> 4 : compactSizes[12 + (i / 2)] & 0xF) : throw new InvalidDataException("The sample sizes are truncated"),
                    8 => 12 + i < compactSizes.Length ? compactSizes[12 + i] : throw new InvalidDataException("The sample sizes are truncated"),
                    16 => 12 + (2 * i) + 2 <= compactSizes.Length ? BinaryPrimitives.ReadUInt16BigEndian(compactSizes[(12 + (2 * i))..]) : throw new InvalidDataException("The sample sizes are truncated"),
                    _ => throw new InvalidDataException("The sample sizes are invalid"),
                };
            }
        }

        // The offsets of the samples: the chunks and the number of samples in each chunk
        var isLarge = chunkOffsets.IsEmpty;
        var offsets = isLarge ? largeChunkOffsets : chunkOffsets;
        if (offsets.Length < 8 || samplesPerChunk.Length < 8)
            throw new InvalidDataException("A track has no chunk table");

        var chunkCount = BinaryPrimitives.ReadUInt32BigEndian(offsets[4..]);
        var entrySize = isLarge ? 8 : 4;
        if (chunkCount > (offsets.Length - 8) / entrySize)
            throw new InvalidDataException("The chunk offsets are truncated");

        var sampleOffsets = new long[count];
        var stscCount = BinaryPrimitives.ReadUInt32BigEndian(samplesPerChunk[4..]);
        if (stscCount > (samplesPerChunk.Length - 8) / 12)
            throw new InvalidDataException("The sample-to-chunk table is truncated");

        var sample = 0;
        for (var entry = 0; entry < stscCount && sample < count; entry++)
        {
            var firstChunk = BinaryPrimitives.ReadUInt32BigEndian(samplesPerChunk[(8 + (12 * entry))..]);
            var samplesInChunk = BinaryPrimitives.ReadUInt32BigEndian(samplesPerChunk[(12 + (12 * entry))..]);
            var lastChunk = entry + 1 < stscCount ? BinaryPrimitives.ReadUInt32BigEndian(samplesPerChunk[(20 + (12 * entry))..]) - 1 : chunkCount;
            if (firstChunk == 0 || samplesInChunk == 0)
                throw new InvalidDataException("The sample-to-chunk table is invalid");

            for (var chunk = firstChunk; chunk <= lastChunk && chunk <= chunkCount && sample < count; chunk++)
            {
                var chunkOffset = isLarge ? (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(offsets[(int)(8 + (8 * (chunk - 1)))..]), long.MaxValue / 2) : BinaryPrimitives.ReadUInt32BigEndian(offsets[(int)(8 + (4 * (chunk - 1)))..]);
                for (var i = 0; i < samplesInChunk && sample < count; i++)
                {
                    sampleOffsets[sample] = chunkOffset;
                    chunkOffset += sampleSizes[sample];
                    sample++;
                }
            }
        }

        if (sample < count)
            throw new InvalidDataException("The chunks do not hold every sample");

        // The decoding times, the composition offsets and the sync samples
        var durations = ExpandRuns(timeToSample, count, signed: false);
        var compositions = compositionOffsets.IsEmpty ? null : ExpandRuns(compositionOffsets, count, signed: true);
        HashSet<uint>? sync = null;
        if (syncSamples.Length >= 8)
        {
            sync = [];
            var syncCount = BinaryPrimitives.ReadUInt32BigEndian(syncSamples[4..]);
            for (var i = 0; i < syncCount && 8 + (4 * i) + 4 <= syncSamples.Length; i++)
            {
                sync.Add(BinaryPrimitives.ReadUInt32BigEndian(syncSamples[(8 + (4 * i))..]));
            }
        }

        long decodeTime = 0;
        for (var i = 0; i < count; i++)
        {
            if (i >= state.IndexedSamples)
            {
                var presentation = decodeTime + (compositions?[i] ?? 0) - state.MediaTime;
                AddPacket(state.Id, sampleOffsets[i], sampleSizes[i], ToMicroseconds(presentation, state.Timescale) + state.EmptyDuration, ToMicroseconds(durations[i], state.Timescale), sync is null || sync.Contains((uint)(i + 1)));
            }

            decodeTime += durations[i];
        }

        state.IndexedSamples = count;
        state.NextDecodeTime = decodeTime;
    }

    private static long[] ExpandRuns(ReadOnlySpan<byte> table, int count, bool signed)
    {
        var result = new long[count];
        if (table.Length < 8)
            return result;

        var entryCount = BinaryPrimitives.ReadUInt32BigEndian(table[4..]);
        var sample = 0;
        for (var i = 0; i < entryCount && 8 + (8 * i) + 8 <= table.Length && sample < count; i++)
        {
            var runLength = BinaryPrimitives.ReadUInt32BigEndian(table[(8 + (8 * i))..]);
            long value = signed ? BinaryPrimitives.ReadInt32BigEndian(table[(12 + (8 * i))..]) : BinaryPrimitives.ReadUInt32BigEndian(table[(12 + (8 * i))..]);
            for (var j = 0; j < runLength && sample < count; j++)
            {
                result[sample++] = value;
            }
        }

        return result;
    }

    private void ParseMovieFragment(ReadOnlySpan<byte> fragment, long fragmentOffset)
    {
        // ISO/IEC 14496-12, 8.8.7: without an explicit base, the data of a track fragment follows the data of the previous one,
        // and the data of the first one starts at the movie fragment box
        long? previousDataEnd = null;
        foreach (var child in ReadChildren(fragment))
        {
            if (child.Type != "traf")
                continue;

            var trackFragment = fragment.Slice(child.Offset, child.Length);
            var header = FindChild(trackFragment, "tfhd");
            if (header.Length < 8 || !_states.TryGetValue(BinaryPrimitives.ReadUInt32BigEndian(header[4..]), out var state))
                continue;

            var defaults = ReadTrackFragmentHeader(header, state);
            var baseOffset = defaults.BaseOffset ?? (defaults.IsBaseMovieFragment ? fragmentOffset : previousDataEnd ?? fragmentOffset);
            var decodeTime = FindChild(trackFragment, "tfdt") is { Length: >= 8 } tfdt
                ? (tfdt[0] == 1 && tfdt.Length >= 12 ? (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(tfdt[4..]), long.MaxValue / 4) : BinaryPrimitives.ReadUInt32BigEndian(tfdt[4..]))
                : state.NextDecodeTime;

            // A run without a data offset follows the data of the previous run
            var dataPosition = baseOffset;
            foreach (var run in ReadChildren(trackFragment))
            {
                if (run.Type == "trun")
                {
                    decodeTime = ParseTrackRun(trackFragment.Slice(run.Offset, run.Length), state, baseOffset, ref dataPosition, decodeTime, defaults.SampleDuration, defaults.SampleSize, defaults.SampleFlags);
                }
            }

            state.NextDecodeTime = decodeTime;
            previousDataEnd = dataPosition;
        }
    }

    private readonly record struct TrackFragmentHeader(long? BaseOffset, bool IsBaseMovieFragment, uint SampleDuration, uint SampleSize, uint SampleFlags);

    /// <summary>Reads the content of a <c>tfhd</c> box (at least 8 bytes): the position of the data and the default values of the samples.</summary>
    private static TrackFragmentHeader ReadTrackFragmentHeader(ReadOnlySpan<byte> header, TrackState state)
    {
        var flags = BinaryPrimitives.ReadUInt32BigEndian(header) & 0xFFFFFF;
        var position = 8;
        long? baseOffset = null;
        if ((flags & 0x1) != 0 && position + 8 <= header.Length)
        {
            baseOffset = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(header[position..]), long.MaxValue / 2);
            position += 8;
        }

        if ((flags & 0x2) != 0)
        {
            position += 4;
        }

        var defaultDuration = state.DefaultDuration;
        var defaultSize = state.DefaultSize;
        var defaultFlags = state.DefaultFlags;
        if ((flags & 0x8) != 0 && position + 4 <= header.Length)
        {
            defaultDuration = BinaryPrimitives.ReadUInt32BigEndian(header[position..]);
            position += 4;
        }

        if ((flags & 0x10) != 0 && position + 4 <= header.Length)
        {
            defaultSize = BinaryPrimitives.ReadUInt32BigEndian(header[position..]);
            position += 4;
        }

        if ((flags & 0x20) != 0 && position + 4 <= header.Length)
        {
            defaultFlags = BinaryPrimitives.ReadUInt32BigEndian(header[position..]);
        }

        return new TrackFragmentHeader(baseOffset, (flags & 0x20000) != 0, defaultDuration, defaultSize, defaultFlags);
    }

    /// <summary>
    /// Returns the length of the content that the samples of the track runs without sizes need: a few bytes can describe
    /// millions of samples of the default size, which are only indexed once the resource has the size they claim.
    /// </summary>
    private ulong GetTrackRunsLength(ReadOnlySpan<byte> fragment)
    {
        ulong result = 0;
        foreach (var child in ReadChildren(fragment))
        {
            if (child.Type != "traf")
                continue;

            var trackFragment = fragment.Slice(child.Offset, child.Length);
            var header = FindChild(trackFragment, "tfhd");
            if (header.Length < 8 || !_states.TryGetValue(BinaryPrimitives.ReadUInt32BigEndian(header[4..]), out var state))
                continue;

            var defaultSize = ReadTrackFragmentHeader(header, state).SampleSize;
            foreach (var box in ReadChildren(trackFragment))
            {
                if (box.Type != "trun" || box.Length < 8)
                    continue;

                var run = trackFragment.Slice(box.Offset, box.Length);
                var hasSizes = (BinaryPrimitives.ReadUInt32BigEndian(run) & 0x200) != 0;
                if (!hasSizes)
                {
                    result = Math.Max(result, GetSamplesLength(BinaryPrimitives.ReadUInt32BigEndian(run[4..]), defaultSize));
                }
            }
        }

        return result;
    }

    /// <summary>Returns the length of samples of the same size, counted as 1 byte at least.</summary>
    private static ulong GetSamplesLength(uint count, uint size) => count * (ulong)Math.Max(size, 1);

    private long ParseTrackRun(ReadOnlySpan<byte> run, TrackState state, long baseOffset, ref long dataPosition, long decodeTime, uint defaultDuration, uint defaultSize, uint defaultFlags)
    {
        if (run.Length < 8)
            return decodeTime;

        var version = run[0];
        var flags = BinaryPrimitives.ReadUInt32BigEndian(run) & 0xFFFFFF;
        var count = BinaryPrimitives.ReadUInt32BigEndian(run[4..]);
        var position = 8;
        var offset = dataPosition;
        if ((flags & 0x1) != 0)
        {
            if (position + 4 > run.Length)
                return decodeTime;

            offset = baseOffset + BinaryPrimitives.ReadInt32BigEndian(run[position..]);
            position += 4;
        }

        uint? firstFlags = null;
        if ((flags & 0x4) != 0)
        {
            if (position + 4 > run.Length)
                return decodeTime;

            firstFlags = BinaryPrimitives.ReadUInt32BigEndian(run[position..]);
            position += 4;
        }

        var entrySize = (((flags & 0x100) != 0) ? 4 : 0) + (((flags & 0x200) != 0) ? 4 : 0) + (((flags & 0x400) != 0) ? 4 : 0) + (((flags & 0x800) != 0) ? 4 : 0);
        if (entrySize > 0 && count > (run.Length - position) / entrySize)
            throw new InvalidDataException("A track run is truncated");

        if (count > MaxPackets)
            throw new InvalidDataException("A track run has too many samples");

        // The samples of a run without sizes have the default size (at least 1 byte): the resource holds their data
        if ((flags & 0x200) == 0 && GetSamplesLength(count, defaultSize) > (ulong)Content.Length)
            throw new InvalidDataException("The samples of a track run are larger than the resource");

        ChargeSamples(count);

        for (var i = 0; i < count; i++)
        {
            var duration = defaultDuration;
            var size = defaultSize;
            var sampleFlags = i == 0 && firstFlags is { } first ? first : defaultFlags;
            long compositionOffset = 0;
            if ((flags & 0x100) != 0)
            {
                duration = BinaryPrimitives.ReadUInt32BigEndian(run[position..]);
                position += 4;
            }

            if ((flags & 0x200) != 0)
            {
                size = BinaryPrimitives.ReadUInt32BigEndian(run[position..]);
                position += 4;
            }

            if ((flags & 0x400) != 0)
            {
                sampleFlags = BinaryPrimitives.ReadUInt32BigEndian(run[position..]);
                position += 4;
            }

            if ((flags & 0x800) != 0)
            {
                compositionOffset = version == 0 ? BinaryPrimitives.ReadUInt32BigEndian(run[position..]) : BinaryPrimitives.ReadInt32BigEndian(run[position..]);
                position += 4;
            }

            if (size > int.MaxValue)
                throw new InvalidDataException("A sample is too large");

            var isKey = (sampleFlags & 0x10000) == 0;
            var presentation = decodeTime + compositionOffset - state.MediaTime;
            AddPacket(state.Id, offset, (int)size, ToMicroseconds(presentation, state.Timescale) + state.EmptyDuration, ToMicroseconds(duration, state.Timescale), isKey);
            offset += size;
            decodeTime += duration;
        }

        dataPosition = offset;
        return decodeTime;
    }

    private static long ToMicroseconds(long value, uint timescale) => (long)Math.Round(value * 1_000_000.0 / timescale, MidpointRounding.AwayFromZero);

    /// <summary>A track whose samples are not all indexed: its sample table is at <paramref name="TableOffset"/> in the content.</summary>
    private sealed record PendingSamples(TrackState State, int TableOffset, int TableLength, uint SampleSize, int SampleCount);

    private sealed class TrackState(uint id, uint timescale)
    {
        public uint Id { get; } = id;

        public uint Timescale { get; } = timescale;

        /// <summary>Gets or sets the media time of the first edit: the time of the media that is presented at 0.</summary>
        public long MediaTime { get; set; }

        /// <summary>Gets or sets the duration of the empty edits before the media, in microseconds.</summary>
        public long EmptyDuration { get; set; }

        /// <summary>Gets or sets the number of samples of the tables of the movie that are indexed.</summary>
        public int IndexedSamples { get; set; }

        public long NextDecodeTime { get; set; }

        public uint DefaultDuration { get; set; }

        public uint DefaultSize { get; set; }

        public uint DefaultFlags { get; set; }
    }
}
