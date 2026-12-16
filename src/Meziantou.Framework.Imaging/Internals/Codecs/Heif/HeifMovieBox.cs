using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The image sequence of an AVIF file, resolved from its <c>moov</c> box (ISO/IEC 14496-12, section 8 and the AV1 Image File
/// Format specification, section 3 "Image Sequences"): the track of the color images, the track of their alpha planes, and
/// the number of times the sequence is played.
/// </summary>
internal sealed class HeifMovieBox : IDisposable
{
    // The fields of a visual sample entry that precede its boxes: 8 bytes of sample entry, then 70 bytes
    private const int VisualSampleEntryLength = 78;

    // An image sequence has a color track, and maybe an alpha track and a few others; each track costs a few hundred bytes
    // even when its box is empty, so a moov box cannot hold millions of them
    private const int MaxTracks = 1024;

    private readonly List<HeifTrack> _tracks = [];

    // The first track of each identifier: the track extends boxes and the track fragments find their track by its
    // identifier, and a sequence can have many of both
    private readonly Dictionary<uint, HeifTrack> _tracksById = [];
    private readonly List<(uint TrackId, uint DescriptionIndex, uint Duration, uint Size)> _trackExtends = [];
    private uint _timescale;

    private HeifMovieBox()
    {
    }

    /// <summary>Gets the track of the color images.</summary>
    public HeifTrack Color { get; private set; } = null!;

    /// <summary>Gets the format whose codec the images of the sequence are coded with.</summary>
    public HeifCodecBinding Binding { get; private set; } = null!;

    /// <summary>Gets the track of the alpha planes, or <see langword="null"/> for an opaque sequence.</summary>
    public HeifTrack? Alpha { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the color samples are multiplied by the alpha of their pixel: a <c>prem</c> track
    /// reference from the color track to its alpha track.
    /// </summary>
    public bool IsPremultiplied { get; private set; }

    /// <summary>Gets the number of images of the sequence: the images of the color track that are shown.</summary>
    public long FrameCount => Timeline?.PresentedCount ?? Color.SampleCount;

    /// <summary>
    /// Gets the number of images of the color track, which are decoded in their order whether they are shown or not. It
    /// grows with the movie fragments of a fragmented sequence.
    /// </summary>
    public long SampleCount => Color.SampleCount;

    /// <summary>
    /// Gets a value indicating whether the movie announces movie fragments (an <c>mvex</c> box, ISO/IEC 14496-12, section
    /// 8.8.1): the images of the sequence are then described by the <c>moof</c> boxes that follow, and their number is
    /// only known at the end of the file.
    /// </summary>
    public bool IsFragmented { get; private set; }

    /// <summary>Returns the color track or the alpha track with an identifier, or <see langword="null"/>.</summary>
    public HeifTrack? FindTrack(uint id) => Color.Id == id ? Color : Alpha is { } alpha && alpha.Id == id ? alpha : null;

    /// <summary>Returns the track with an identifier, whatever it holds, or <see langword="null"/>.</summary>
    public HeifTrack? FindAnyTrack(uint id) => _tracksById.GetValueOrDefault(id);

    /// <summary>
    /// Gets the presentation of the images of the color track through its edit list, or <see langword="null"/> when every
    /// image is shown for its duration: a track without edit list, or whose only edit plays the media from its start.
    /// </summary>
    public HeifEditTimeline? Timeline { get; private set; }

    /// <summary>
    /// Gets how the next image of the color track is shown. The images are read in their order: the first call is about
    /// the first image, whose index is given for the tracks without edit timeline.
    /// </summary>
    /// <param name="index">The index of the image in the track.</param>
    /// <param name="duration">Receives the time the image is shown for.</param>
    /// <returns><see langword="false"/> when the edit list of the track leaves the image out.</returns>
    public bool TryGetNextDuration(int index, out FrameDuration duration)
    {
        if (Timeline is { } timeline)
            return timeline.TryGetNext(Color, out duration);

        duration = new FrameDuration(Color.GetPresentationDuration(index), Color.Timescale);
        return true;
    }

    /// <summary>
    /// Gets the number of times the sequence is played, or <see langword="null"/> when it repeats forever. The edit list of the
    /// color track gives the duration of one play, and the track header the duration of all of them (AV1 Image File Format
    /// specification, section 3.2). A sequence without edit list, whose number of repetitions is not known, repeats forever.
    /// </summary>
    public int? TotalPlays
    {
        get
        {
            var track = Color;
            if (!track.HasEditList)
                return null;

            if (!track.IsRepeating)
                return 1;

            if (track.Duration is ulong.MaxValue || track.SegmentDuration is 0 or ulong.MaxValue)
                return null;

            // A number of plays that is not a 32-bit number stands for a sequence that repeats forever
            var plays = (track.Duration / track.SegmentDuration) + (track.Duration % track.SegmentDuration is 0 ? 0UL : 1UL);
            return plays > int.MaxValue ? null : (int)Math.Max(plays, 1);
        }
    }

    /// <summary>Resolves the image sequence of a <c>moov</c> box.</summary>
    /// <param name="binding">The format of the file, which knows the sample entries of its codec.</param>
    /// <param name="alternate">A second format that the brands of the file declare, or <see langword="null"/>.</param>
    /// <param name="payload">The payload of the box.</param>
    /// <param name="scope">The allocation scope of the operation, which the sample tables are rented from.</param>
    /// <param name="maxSamples">The number of samples to locate in each track: the frames that the operation may process.</param>
    /// <exception cref="InvalidImageContentException">The description of the sequence is inconsistent.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The sequence uses a feature that is not supported.</exception>
    /// <exception cref="ImageResourceLimitException">The sequence exceeds a resource limit.</exception>
    public static HeifMovieBox Parse(HeifCodecBinding binding, HeifCodecBinding? alternate, ReadOnlySpan<byte> payload, AllocationScope scope, int maxSamples)
    {
        var movie = new HeifMovieBox();
        try
        {
            var reader = new HeifBoxReader(payload, binding);
            while (reader.TryReadBox(out var type, out var offset, out var box))
            {
                if (type is HeifFormat.Mvhd)
                {
                    var (version, _) = box.ReadFullBoxHeader();
                    box.ReadBytes(version is 1 ? 16 : 8);
                    movie._timescale = box.ReadUInt32();
                    continue;
                }

                if (type is HeifFormat.Mvex)
                {
                    // ISO/IEC 14496-12, section 8.8.3 "Track Extends Box": the defaults of the samples of the fragments
                    movie.IsFragmented = true;
                    while (box.TryReadBox(out var extendsType, out _, out var extends))
                    {
                        if (extendsType is not HeifFormat.Trex)
                            continue;

                        extends.ReadFullBoxHeader();
                        movie._trackExtends.Add((extends.ReadUInt32(), extends.ReadUInt32(), extends.ReadUInt32(), extends.ReadUInt32()));
                    }

                    continue;
                }

                if (type is not HeifFormat.Trak)
                    continue;

                if (movie._tracks.Count is MaxTracks)
                    throw binding.Unsupported($"The {binding.Name} image sequence has more than {MaxTracks} tracks.", "track count");

                var track = new HeifTrack();
                movie._tracks.Add(track);
                ParseTrack(box, offset, alternate, track, scope, maxSamples);
                movie._tracksById.TryAdd(track.Id, track);
            }

            foreach (var (id, descriptionIndex, duration, size) in movie._trackExtends)
            {
                if (movie.FindAnyTrack(id) is { } extended)
                {
                    extended.HasTrackExtends = true;
                    extended.DefaultSampleDescriptionIndex = descriptionIndex;
                    extended.DefaultSampleDuration = duration;
                    extended.DefaultSampleSize = size;
                }
            }

            movie.SelectTracks(binding);
            return movie;
        }
        catch
        {
            movie.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var track in _tracks)
        {
            track.Dispose();
        }

        _tracks.Clear();
        _tracksById.Clear();
    }

    private void SelectTracks(HeifCodecBinding binding)
    {
        HeifTrack? color = null;
        foreach (var track in _tracks)
        {
            // The samples of a fragmented sequence may all be in its fragments
            if (track.HandlerType is HeifFormat.Pict && track.HasCodedSampleEntry && (track.SampleCount > 0 || (IsFragmented && track.HasTrackExtends)))
            {
                color = track;
                break;
            }
        }

        Color = color ?? throw binding.Invalid($"the image sequence has no track of {binding.CodecName} images.");

        // The images of the sequence are the ones of the codec of its color track
        binding = color.Binding!;
        Binding = binding;

        // A format that does not read the orientation of a sequence ignores the matrix of the header of its tracks
        if (!binding.Supports(HeifContainerFeatures.SequenceOrientation))
        {
            foreach (var track in _tracks)
            {
                track.Orientation = ExifOrientation.TopLeft;
            }
        }

        if (color.Timescale is 0)
            throw binding.Invalid("the time scale of the image sequence is zero.");

        if (IsFragmented && !binding.Supports(HeifContainerFeatures.Fragments))
            throw binding.Unsupported($"The {binding.Name} file is fragmented.", "fragmented image sequences");

        if (!binding.Supports(HeifContainerFeatures.EditLists))
        {
            // The only edit plays the whole track: it starts at the first image that is presented, whose presentation
            // time is not 0 when the codec reorders its images
            if (color.HasEditList && (color.Edits.Count is not 1 || (color.Edits[0].MediaTime is not 0 && color.Edits[0].MediaTime != color.FirstPresentationTime) || !ReachesLastImage(color)))
                throw binding.Unsupported($"The {binding.Name} image sequence has an edit list that does not play the whole track.", "edit list");
        }
        else if (IsFragmented)
        {
            // The media of a fragmented sequence is not known when its edit list is read: only the edit that plays it
            // from its start is supported
            if (color.HasEditList && (color.Edits.Count is not 1 || color.Edits[0].MediaTime is not 0))
                throw binding.Unsupported($"The {binding.Name} image sequence is fragmented and has an edit list that selects parts of its media.", "edit list of a fragmented image sequence");
        }
        else if (color.HasEditList && !PlaysWholeMedia(color))
        {
            // The usual edit list of an image sequence has one edit that plays the media from its start: every image is
            // shown for its duration. The duration of the edit, which is in units of the time scale of the movie, is
            // rounded by the writers: an edit that reaches the last image plays the whole media (it also does when it
            // ends where the last image starts and that image has no duration). Any other edit list selects parts of
            // the media
            Timeline = HeifEditTimeline.Create(color, _timescale);
            if (Timeline.PresentedCount is 0)
                throw binding.Invalid("the edit list of the image sequence shows no image.");
        }

        foreach (var track in _tracks)
        {
            if (ReferenceEquals(track, color) || !ReferenceEquals(track.Binding, binding) || !track.AuxiliaryOf.Contains(color.Id) || !track.IsAlphaOf(binding))
                continue;

            if (track.SampleCount != color.SampleCount)
                throw binding.Invalid("the alpha track does not have the number of images of the color track.");

            // The alpha plane of an image is shown with it: an alpha track with an edit list of its own must select the
            // same images for the same times
            if (track.HasEditList && (!color.HasEditList || track.Timescale != color.Timescale || !track.Edits.SequenceEqual(color.Edits)))
                throw binding.Unsupported($"The alpha track of the {binding.Name} image sequence does not have the edit list of the color track.", "alpha track with another edit list");

            if (track.Size != color.Size)
                throw binding.Unsupported($"The alpha plane of the {binding.Name} image sequence does not have the size of the color images.", "alpha plane of a different size");

            // The clean aperture and the orientation of the color images apply to their alpha planes, whose track declares
            // the same ones or none
            if ((track.CleanAperture is { } alphaAperture && alphaAperture != color.Crop) || (track.Orientation is not ExifOrientation.TopLeft && track.Orientation != color.Orientation))
                throw binding.Unsupported($"The alpha track of the {binding.Name} image sequence is not transformed as the color track.", "alpha plane with other transformations");

            Alpha = track;
            break;
        }

        // The colors are premultiplied by the alpha track that the color track refers to, which is its own
        if (color.PremultipliedBy.Count > 0)
        {
            if (!binding.Supports(HeifContainerFeatures.PremultipliedAlpha))
                throw binding.Unsupported($"The {binding.Name} image sequence has premultiplied alpha.", "premultiplied alpha");

            if (Alpha is not { } alpha || !color.PremultipliedBy.Contains(alpha.Id))
                throw binding.Invalid("the image sequence is premultiplied by a track that is not its alpha track.");

            IsPremultiplied = true;
        }
    }

    // ISO/IEC 14496-12, section 8.3.2 "Track Header Box": the matrix { a, b, u, c, d, v, x, y, w } maps a point (p, q) of
    // the images to the point (a p + c q + x, b p + d q + y) of the presentation, in 16.16 fixed point (2.30 for u, v and
    // w, which are 0, 0 and 1). The eight matrices whose a, b, c and d are 0, 1 or -1 turn the images by quarter turns
    // and mirror them: they are the eight orientations, whatever the translation that brings the result back to positive
    // coordinates. Any other matrix places the track in the presentation of a player, like the width and the height of
    // the box: it does not describe the images, which are returned as they are stored
    private static ExifOrientation ReadOrientation(ref HeifBoxReader reader)
    {
        const int One = 0x00010000;
        var a = reader.ReadInt32();
        var b = reader.ReadInt32();
        var u = reader.ReadInt32();
        var c = reader.ReadInt32();
        var d = reader.ReadInt32();
        var v = reader.ReadInt32();
        reader.ReadInt32();
        reader.ReadInt32();
        var w = reader.ReadInt32();
        if (u is not 0 || v is not 0 || w is not 0x40000000)
            return ExifOrientation.TopLeft;

        return (a, b, c, d) switch
        {
            (-One, 0, 0, One) => ExifOrientation.TopRight, // the columns are mirrored
            (-One, 0, 0, -One) => ExifOrientation.BottomRight, // a half turn
            (One, 0, 0, -One) => ExifOrientation.BottomLeft, // the rows are mirrored
            (0, One, One, 0) => ExifOrientation.LeftTop, // the columns become the rows
            (0, One, -One, 0) => ExifOrientation.RightTop, // a quarter turn clockwise
            (0, -One, -One, 0) => ExifOrientation.RightBottom,
            (0, -One, One, 0) => ExifOrientation.LeftBottom, // a quarter turn anti-clockwise
            _ => ExifOrientation.TopLeft,
        };
    }

    // ISO/IEC 14496-12, section 8.3.1 "Track Box"
    private static void ParseTrack(HeifBoxReader reader, int baseOffset, HeifCodecBinding? alternate, HeifTrack track, AllocationScope scope, int maxSamples)
    {
        // The edit list is read first, wherever it is in the track: an edit list that selects parts of the media needs
        // the duration of every sample, which is otherwise kept for the located samples only
        var edits = reader;
        while (edits.TryReadBox(out var type, out _, out var box))
        {
            if (type is not HeifFormat.Edts)
                continue;

            while (box.TryReadBox(out var editType, out _, out var edit))
            {
                if (editType is HeifFormat.Elst)
                    ParseEditList(edit, track);
            }
        }

        while (reader.TryReadBox(out var type, out var offset, out var box))
        {
            switch (type)
            {
                case HeifFormat.Tkhd:
                {
                    var (version, _) = box.ReadFullBoxHeader();
                    box.ReadBytes(version is 1 ? 16 : 8);
                    track.Id = box.ReadUInt32();
                    box.ReadUInt32();
                    if (version is 1)
                    {
                        track.Duration = box.ReadUInt64();
                    }
                    else
                    {
                        var duration = box.ReadUInt32();
                        track.Duration = duration is uint.MaxValue ? ulong.MaxValue : duration;
                    }

                    // Two reserved words, the layer, the alternate group, the volume and a reserved field, then the matrix
                    if (box.Remaining >= 16 + 36)
                    {
                        box.ReadBytes(16);
                        track.Orientation = ReadOrientation(ref box);
                    }

                    break;
                }

                case HeifFormat.Tref:
                    while (box.TryReadBox(out var referenceType, out _, out var reference))
                    {
                        while (!reference.IsEnd)
                        {
                            var id = reference.ReadUInt32();
                            if (referenceType is HeifFormat.Auxl)
                            {
                                track.AuxiliaryOf.Add(id);
                            }
                            else if (referenceType is HeifFormat.Prem)
                            {
                                track.PremultipliedBy.Add(id);
                            }
                        }
                    }

                    break;
                case HeifFormat.Meta:
                    track.Meta = (baseOffset + offset, box.Remaining);
                    break;
                case HeifFormat.Mdia:
                    ParseMedia(box, baseOffset + offset, alternate, track, scope, maxSamples);
                    break;
                default:
                    break;
            }
        }
    }

    // Returns whether the edit list is the one edit that plays the media from its start to its last image at least
    private bool PlaysWholeMedia(HeifTrack track)
        => track.Edits.Count is 1 && track.Edits[0].MediaTime is 0 && ReachesLastImage(track);

    // Returns whether the edits of a track last until its last image starts at least. The duration of an edit is in units
    // of the time scale of the movie, and the writers round it: an edit that ends where the last image starts plays it
    // when the image has no duration
    private bool ReachesLastImage(HeifTrack track)
    {
        if (track.SegmentDuration is 0 or ulong.MaxValue || _timescale is 0)
            return true;

        var lastImageStart = track.MediaDuration - Math.Min(track.MediaDuration, track.LastSampleDuration);
        var editEnd = (UInt128)track.SegmentDuration * track.Timescale;
        var lastStart = (UInt128)lastImageStart * _timescale;
        return editEnd > lastStart || (editEnd == lastStart && track.LastSampleDuration is 0);
    }

    // ISO/IEC 14496-12, section 8.6.6 "Edit List Box": each edit plays a part of the media, at its normal rate. The edit
    // list of an image sequence repeats when its flag says so (AV1 Image File Format, section 3.2)
    private static void ParseEditList(HeifBoxReader reader, HeifTrack track)
    {
        var binding = reader.Binding;
        var (version, flags) = reader.ReadFullBoxHeader();
        var entryCount = reader.ReadUInt32();
        if (entryCount is 0)
            return;

        ulong total = 0;
        var hasOpenEdit = false;
        for (uint i = 0; i < entryCount; i++)
        {
            ulong segmentDuration;
            long mediaTime;
            if (version is 1)
            {
                segmentDuration = reader.ReadUInt64();
                mediaTime = (long)reader.ReadUInt64();
            }
            else
            {
                var duration = reader.ReadUInt32();
                segmentDuration = duration is uint.MaxValue ? ulong.MaxValue : duration;
                mediaTime = reader.ReadInt32();
            }

            // A media time of -1 is an empty edit, which shows nothing for its duration: an image sequence has no way to
            // show nothing. The media rate is 1; 0 would hold an image for the duration of the edit
            var mediaRate = reader.ReadUInt32();
            if (mediaTime is -1)
                throw binding.Unsupported($"The {binding.Name} image sequence has an edit list with an empty edit.", "edit list");

            if (mediaTime < 0)
                throw binding.Invalid("the media time of an edit is negative.");

            if (mediaRate is not 0x00010000)
                throw binding.Unsupported($"The {binding.Name} image sequence has an edit list that does not play the media at its normal rate.", "edit list");

            track.Edits.Add((segmentDuration, mediaTime));
            hasOpenEdit |= segmentDuration is 0 or ulong.MaxValue;
            total = segmentDuration > ulong.MaxValue - total ? ulong.MaxValue : total + segmentDuration;
        }

        track.HasEditList = true;
        track.IsRepeating = (flags & 1) is not 0;
        track.SegmentDuration = hasOpenEdit ? ulong.MaxValue : total;
    }

    // ISO/IEC 14496-12, section 8.4.1 "Media Box"
    private static void ParseMedia(HeifBoxReader reader, int baseOffset, HeifCodecBinding? alternate, HeifTrack track, AllocationScope scope, int maxSamples)
    {
        while (reader.TryReadBox(out var type, out var offset, out var box))
        {
            switch (type)
            {
                case HeifFormat.Mdhd:
                {
                    var (version, _) = box.ReadFullBoxHeader();
                    box.ReadBytes(version is 1 ? 16 : 8);
                    track.Timescale = box.ReadUInt32();
                    break;
                }

                case HeifFormat.Hdlr:
                    box.ReadFullBoxHeader();
                    box.ReadUInt32();
                    track.HandlerType = box.ReadUInt32();
                    break;
                case HeifFormat.Minf:
                    while (box.TryReadBox(out var informationType, out var informationOffset, out var information))
                    {
                        if (informationType is HeifFormat.Stbl)
                            ParseSampleTable(information, baseOffset + offset + informationOffset, alternate, track, scope, maxSamples);
                    }

                    break;
                default:
                    break;
            }
        }
    }

    // ISO/IEC 14496-12, section 8.5.1 "Sample Table Box"
    private static void ParseSampleTable(HeifBoxReader reader, int baseOffset, HeifCodecBinding? alternate, HeifTrack track, AllocationScope scope, int maxSamples)
    {
        var binding = reader.Binding;
        HeifBoxReader timeToSample = default;
        HeifBoxReader sampleToChunk = default;
        HeifBoxReader sampleSizes = default;
        HeifBoxReader chunkOffsets = default;
        HeifBoxReader compositionOffsets = default;
        var hasCompositionOffsets = false;
        var hasTimeToSample = false;
        var hasSampleToChunk = false;
        uint sampleSizeType = 0;
        uint chunkOffsetType = 0;
        uint descriptionIndex = 0;
        while (reader.TryReadBox(out var type, out var offset, out var box))
        {
            switch (type)
            {
                case HeifFormat.Stsd:
                    descriptionIndex = ParseSampleDescriptions(box, baseOffset + offset, alternate, track, scope);
                    track.SampleDescriptionIndex = descriptionIndex;
                    break;
                case HeifFormat.Stts:
                    timeToSample = box;
                    hasTimeToSample = true;
                    break;
                case HeifFormat.Ctts:
                    compositionOffsets = box;
                    hasCompositionOffsets = true;
                    break;
                case HeifFormat.Stsc:
                    sampleToChunk = box;
                    hasSampleToChunk = true;
                    break;
                case HeifFormat.Stsz or HeifFormat.Stz2:
                    sampleSizes = box;
                    sampleSizeType = type;
                    break;
                case HeifFormat.Stco or HeifFormat.Co64:
                    chunkOffsets = box;
                    chunkOffsetType = type;
                    break;
                default:
                    break;
            }
        }

        // A track that is not coded with AV1 is not part of the image sequence
        if (!track.HasCodedSampleEntry)
            return;

        if (!hasTimeToSample || !hasSampleToChunk || sampleSizeType is 0 || chunkOffsetType is 0)
            throw binding.Invalid("the sample table of a track is not complete.");

        // The sizes of the samples (sections 8.7.3.2 "Sample Size Box" and 8.7.3.3 "Compact Sample Size Box")
        sampleSizes.ReadFullBoxHeader();
        uint constantSize = 0;
        var fieldSize = 32;
        if (sampleSizeType is HeifFormat.Stsz)
        {
            constantSize = sampleSizes.ReadUInt32();
        }
        else
        {
            sampleSizes.ReadBytes(3);
            fieldSize = sampleSizes.ReadByte();
            if (fieldSize is not (4 or 8 or 16))
                throw binding.Invalid("the sample sizes of a track are not valid.");
        }

        var sampleCount = sampleSizes.ReadUInt32();
        track.SampleCount = sampleCount;
        var located = (int)Math.Min(sampleCount, (uint)maxSamples);
        track.AllocateSamples(scope, located, out var offsets, out var sizes);
        var nibbles = 0;
        for (var i = 0; i < located; i++)
        {
            uint size;
            if (constantSize is not 0)
            {
                size = constantSize;
            }
            else if (fieldSize is 4)
            {
                // Two sizes in a byte, the first one in its high bits
                if ((i & 1) is 0)
                    nibbles = sampleSizes.ReadByte();

                size = (uint)((i & 1) is 0 ? nibbles >> 4 : nibbles & 0xF);
            }
            else if (fieldSize is 8)
            {
                size = sampleSizes.ReadByte();
            }
            else
            {
                size = fieldSize is 16 ? sampleSizes.ReadUInt16() : sampleSizes.ReadUInt32();
            }

            if (size is 0 || size > CheckedSizes.MaxBufferLength)
                throw binding.Invalid("the size of a sample is not valid.");

            sizes[i] = (int)size;
        }

        // The durations of the samples (section 8.6.1.2 "Decoding Time to Sample Box")
        timeToSample.ReadFullBoxHeader();
        var durationCount = timeToSample.ReadUInt32();
        long covered = 0;
        ulong mediaDuration = 0;
        for (uint i = 0; i < durationCount; i++)
        {
            // The counts of the runs add up to the number of samples: a run that goes beyond the last sample describes
            // no other sample
            var count = (uint)Math.Min(timeToSample.ReadUInt32(), sampleCount - covered);
            var delta = timeToSample.ReadUInt32();
            if (count is 0)
                continue;

            // Only the durations of the located samples are kept; the others take part in the duration of the track.
            // An edit list that may select parts of the media needs them all: a run is no larger than its entry in the box
            if (covered < located || track.Edits.Count > 1 || track.Edits is [{ MediaTime: not 0 } or { SegmentDuration: not (0 or ulong.MaxValue) }])
                track.Durations.Add((count, delta));

            covered += count;
            mediaDuration += (ulong)count * delta;
            track.LastSampleDuration = delta;
        }

        track.MediaDuration = mediaDuration;

        if (covered < located)
            throw binding.Invalid("the sample table of a track does not give the duration of every sample.");

        if (hasCompositionOffsets && track.Binding is { MaxReorderedSamples: > 0 })
        {
            ReadPresentationTimes(compositionOffsets, track, scope);
            track.FirstPresentationTime = ReadFirstPresentationTime(compositionOffsets, track);
        }

        // The location of the samples (sections 8.7.4 "Sample To Chunk Box" and 8.7.5 "Chunk Offset Box")
        sampleToChunk.ReadFullBoxHeader();
        var runCount = sampleToChunk.ReadUInt32();
        chunkOffsets.ReadFullBoxHeader();
        var chunkCount = chunkOffsets.ReadUInt32();
        uint samplesPerChunk = 0;
        uint runDescriptionIndex = descriptionIndex;
        uint runsRead = 0;
        ReadNextRun(ref sampleToChunk, out var nextFirstChunk, out var nextSamplesPerChunk, out var nextDescriptionIndex);
        var sample = 0;
        for (uint chunk = 1; chunk <= chunkCount && sample < located; chunk++)
        {
            while (nextFirstChunk is not 0 && nextFirstChunk <= chunk)
            {
                samplesPerChunk = nextSamplesPerChunk;
                runDescriptionIndex = nextDescriptionIndex;
                ReadNextRun(ref sampleToChunk, out nextFirstChunk, out nextSamplesPerChunk, out nextDescriptionIndex);
            }

            var chunkOffset = chunkOffsets.ReadUInt(chunkOffsetType is HeifFormat.Stco ? 4 : 8);
            if (chunkOffset > long.MaxValue)
                throw binding.Invalid("the offset of a chunk is not valid.");

            if (samplesPerChunk is not 0 && runDescriptionIndex != descriptionIndex)
                throw binding.Unsupported($"The {binding.Name} image sequence has several sample descriptions.", "several sample descriptions");

            var offset = (long)chunkOffset;
            for (uint i = 0; i < samplesPerChunk && sample < located; i++)
            {
                offsets[sample] = offset;
                if (offset > long.MaxValue - sizes[sample])
                    throw binding.Invalid("the offset of a chunk is not valid.");

                offset += sizes[sample];
                sample++;
            }
        }

        if (sample < located)
            throw binding.Invalid("the sample table of a track does not locate every sample.");

        // Reads the next run of chunks with the same number of samples; the first chunk of a run is 0 after the last one
        void ReadNextRun(ref HeifBoxReader runs, out uint firstChunk, out uint samples, out uint description)
        {
            firstChunk = 0;
            samples = 0;
            description = 0;
            if (runsRead == runCount)
                return;

            runsRead++;
            firstChunk = runs.ReadUInt32();
            samples = runs.ReadUInt32();
            description = runs.ReadUInt32();
            if (firstChunk is 0)
                throw binding.Invalid("the sample table of a track is not valid.");
        }
    }

    // The presentation time of the first image of a track: the smallest one of all its samples, located or not, so that
    // it does not depend on the number of samples an operation locates. The decoding times increase within a run of
    // composition offsets: the first sample of a run is presented before the others of the run
    private static long ReadFirstPresentationTime(HeifBoxReader reader, HeifTrack track)
    {
        var (version, _) = reader.ReadFullBoxHeader();
        var runCount = reader.ReadUInt32();
        var durations = track.Durations;
        var durationRun = 0;
        long durationsLeft = durations.Count > 0 ? durations[0].Count : 0;
        Int128 decodingTime = 0;
        var first = Int128.MaxValue;
        for (uint run = 0; run < runCount && durationRun < durations.Count && reader.Remaining >= 8; run++)
        {
            long count = reader.ReadUInt32();
            long offset = version is 0 ? reader.ReadUInt32() : reader.ReadInt32();
            if (count is 0)
                continue;

            first = Int128.Min(first, decodingTime + offset);
            while (count > 0 && durationRun < durations.Count)
            {
                var samples = Math.Min(count, durationsLeft);
                decodingTime += (Int128)samples * durations[durationRun].Delta;
                count -= samples;
                durationsLeft -= samples;
                if (durationsLeft is 0 && ++durationRun < durations.Count)
                {
                    durationsLeft = durations[durationRun].Count;
                }
            }

            // A later sample is decoded after this time, and its offset is not below -2^31: it is presented later
            if (decodingTime + int.MinValue > first)
                break;
        }

        return first == Int128.MaxValue ? 0 : (long)Int128.Clamp(first, long.MinValue, long.MaxValue);
    }

    // ISO/IEC 14496-12, section 8.6.1.3 "Composition Time to Sample Box": the presentation time of a sample is its
    // decoding time, which is the sum of the durations of the samples before it, plus its composition offset. The images
    // are presented in the order of these times, and an image lasts until the next one
    private static void ReadPresentationTimes(HeifBoxReader reader, HeifTrack track, AllocationScope scope)
    {
        var binding = reader.Binding;
        var (version, _) = reader.ReadFullBoxHeader();
        if (version > 1)
            throw binding.Unsupported($"The version of the {binding.Name} 'ctts' box is not supported.", "ctts box version");

        var times = track.AllocatePresentationTimes(scope);
        var runCount = reader.ReadUInt32();
        long decodingTime = 0;
        var sample = 0;
        var durationRun = 0;
        long durationRunEnd = track.Durations.Count > 0 ? track.Durations[0].Count : 0;
        var last = long.MinValue;
        for (uint run = 0; run < runCount && sample < times.Length; run++)
        {
            var count = reader.ReadUInt32();

            // The offsets of version 0 are not signed
            long offset = version is 0 ? reader.ReadUInt32() : reader.ReadInt32();
            for (uint i = 0; i < count && sample < times.Length; i++)
            {
                while (sample >= durationRunEnd)
                {
                    durationRun++;
                    durationRunEnd += track.Durations[durationRun].Count;
                }

                var delta = track.Durations[durationRun].Delta;
                var time = decodingTime + offset;
                if (time < 0)
                    throw binding.Invalid("the presentation time of a sample is negative.");

                times[sample++] = time;
                if (time > last)
                {
                    last = time;
                    track.LastPresentedDuration = delta;
                }

                decodingTime += delta;
            }
        }

        if (sample < times.Length)
            throw binding.Invalid("the sample table of a track does not give the composition offset of every sample.");

        times.Sort();
        for (var i = 1; i < times.Length; i++)
        {
            var duration = times[i] - times[i - 1];
            if (duration is 0)
                throw binding.Invalid("two images of the sequence have the same presentation time.");

            if (duration > uint.MaxValue)
                throw binding.Invalid("the duration of an image of the sequence is not valid.");
        }
    }

    // ISO/IEC 14496-12, section 8.5.2 "Sample Description Box"; returns the index of the sample entry of the codec
    private static uint ParseSampleDescriptions(HeifBoxReader reader, int baseOffset, HeifCodecBinding? alternate, HeifTrack track, AllocationScope scope)
    {
        var binding = reader.Binding;
        reader.ReadFullBoxHeader();
        var entryCount = reader.ReadUInt32();
        for (uint index = 1; index <= entryCount; index++)
        {
            if (!reader.TryReadBox(out var type, out var offset, out var entry))
                throw binding.Invalid("the sample descriptions of a track are not complete.");

            // The first sample entry of a codec that a format of the file reads describes the samples of the track
            var codec = binding.IsSampleEntryType(type) ? binding : alternate is not null && alternate.IsSampleEntryType(type) ? alternate : null;
            if (codec is null || track.HasCodedSampleEntry)
                continue;

            // SampleEntry then VisualSampleEntry (section 12.1.3)
            entry.ReadBytes(24);
            var width = entry.ReadUInt16();
            var height = entry.ReadUInt16();
            entry.ReadBytes(VisualSampleEntryLength - 28);
            if (width is 0 || height is 0)
                throw binding.Invalid("the size of the images of a track is zero.");

            track.Size = new Size(width, height);
            var hasConfiguration = false;
            while (entry.TryReadBox(out var childType, out var childOffset, out var child))
            {
                switch (childType)
                {
                    case HeifFormat.Colr:
                    {
                        var colorType = child.ReadUInt32();
                        if (colorType is HeifFormat.Nclx && track.Nclx is null)
                        {
                            var primaries = child.ReadUInt16();
                            var transfer = child.ReadUInt16();
                            var matrix = child.ReadUInt16();
                            var fullRange = (child.ReadByte() & 0x80) is not 0;
                            if (primaries > 255 || transfer > 255 || matrix > 255)
                                throw binding.Invalid("a color description code point is out of range.");

                            track.Nclx = new CicpColorDescription((byte)primaries, (byte)transfer, (byte)matrix, fullRange);
                        }
                        else if (colorType is HeifFormat.Prof or HeifFormat.RICC && track.IccProfile.Length is 0)
                        {
                            track.IccProfile = (baseOffset + offset + childOffset + child.Position, child.Remaining);
                        }

                        break;
                    }

                    case HeifFormat.Auxi:
                        child.ReadFullBoxHeader();
                        track.AuxiliaryType = child.ReadCString().ToArray();
                        break;
                    case HeifFormat.Clap:
                        // The first aperture is the one of the samples, whose size the sample entry gives
                        var aperture = HeifCleanAperture.Read(ref child, track.Size);
                        track.CleanAperture ??= aperture;
                        break;
                    case HeifFormat.Pasp when codec.Supports(HeifContainerFeatures.DisplayMetadata):
                        var pixelAspectRatio = HeifPresentationBoxes.ReadPixelAspectRatio(ref child);
                        track.PixelAspectRatio ??= pixelAspectRatio;
                        break;
                    case HeifFormat.Clli when codec.Supports(HeifContainerFeatures.DisplayMetadata):
                        track.ContentLightLevel ??= HeifPresentationBoxes.ReadContentLightLevel(ref child);
                        break;
                    case HeifFormat.Mdcv when codec.Supports(HeifContainerFeatures.DisplayMetadata):
                        track.MasteringDisplay ??= HeifPresentationBoxes.ReadMasteringDisplay(ref child);
                        break;
                    default:
                        if (childType == codec.ConfigurationBoxType)
                        {
                            (track.BitDepth, track.IsMonochrome, track.SubsamplingX, track.SubsamplingY) = codec.ReadConfigurationRecord(ref child);
                            if (codec.NeedsConfigurationRecord)
                                track.SetConfigurationRecord(scope, child.Data);

                            hasConfiguration = true;
                        }

                        break;
                }
            }

            if (!hasConfiguration)
                throw codec.Invalid($"an {codec.CodecName} track has no configuration record.");

            track.Binding = codec;
            return index;
        }

        return 0;
    }
}
