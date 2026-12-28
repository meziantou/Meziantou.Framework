using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Media;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// A coded frame stored in a track buffer: its position on the media timeline, the description of its track when it was
/// appended, and the encrypted data of a frame that is not decrypted yet (Encrypted Media Extensions).
/// </summary>
internal readonly record struct BufferedFrame(double PresentationTimestamp, double DecodeTimestamp, double Duration, bool IsRandomAccessPoint, int Width, int Height, long ByteCount, EncryptedFrameData? Encrypted = null) : IComparable<BufferedFrame>
{
    /// <summary>The number of frames added to the track buffer before this one: it orders the frames of the same timestamp.</summary>
    public long Sequence { get; init; }

    public double EndTimestamp => PresentationTimestamp + Duration;

    /// <summary>Compares the decode order of two frames of a track buffer.</summary>
    public int CompareTo(BufferedFrame other)
    {
        var result = DecodeTimestamp.CompareTo(other.DecodeTimestamp);
        return result != 0 ? result : Sequence.CompareTo(other.Sequence);
    }

    public static bool operator <(BufferedFrame left, BufferedFrame right) => left.CompareTo(right) < 0;

    public static bool operator <=(BufferedFrame left, BufferedFrame right) => left.CompareTo(right) <= 0;

    public static bool operator >(BufferedFrame left, BufferedFrame right) => left.CompareTo(right) > 0;

    public static bool operator >=(BufferedFrame left, BufferedFrame right) => left.CompareTo(right) >= 0;
}

/// <summary>The encryption and the data of a frame that waits for its key: the frame is decrypted once a key session of the media element has the key.</summary>
internal sealed class EncryptedFrameData(MediaSampleEncryption encryption, byte[] data)
{
    public MediaSampleEncryption Encryption { get; } = encryption;

    public byte[] Data { get; } = data;
}

/// <summary>
/// A track buffer of a <see cref="SourceBuffer"/> (https://w3c.github.io/media-source/#track-buffers): the coded frames of a
/// track (the library does not keep their data), in decode order, and the state of the coded frame processing algorithm for
/// the track.
/// </summary>
internal sealed class TrackBuffer(long trackId, bool isVideo)
{
    // The frames in decode order: the frames that depend on a frame follow it, up to the next random access point
    private readonly SortedBlockList<BufferedFrame> _frames = new();

    // The frames in presentation order: it can be any other order (the bidirectional prediction), so the frames of a time
    // range are found here
    private readonly SortedBlockList<PresentedFrame> _presentedFrames = new();
    private readonly List<MediaTimeRange> _ranges = [];
    private bool _hasRanges = true;

    // The changes of the size of the frames, and the array that the last snapshot of the state got (null once a change is added)
    private readonly List<(double Time, int Width, int Height)> _videoSizes = [];
    private (double Time, int Width, int Height)[]? _videoSizesSnapshot = [];
    private bool _hasVideoSizes = true;
    private long _nextSequence;

    /// <summary>The largest duration of the frames appended to the track buffer so far: the ranges separated by less than this duration are coalesced.</summary>
    private double _maxFrameDuration;

    /// <summary>The largest gap between two frames that is not a discontinuity of the track buffer ranges.</summary>
    public double GapTolerance => _maxFrameDuration;

    public long TrackId { get; set; } = trackId;

    public bool IsVideo { get; } = isVideo;

    /// <summary>The natural size of the frames of the track description of the last initialization segment.</summary>
    public int Width { get; set; }

    public int Height { get; set; }

    public double? LastDecodeTimestamp { get; set; }

    public double? LastFrameDuration { get; set; }

    public double? HighestEndTimestamp { get; set; }

    public bool NeedRandomAccessPoint { get; set; } = true;

    /// <summary>The number of bytes of the media segments of the frames of the track buffer.</summary>
    public long ByteCount { get; private set; }

    /// <summary>The number of frames that wait for their key (Encrypted Media Extensions).</summary>
    public int EncryptedFrameCount { get; private set; }

    /// <summary>Unsets the variables of the current coded frame group.</summary>
    public void ResetGroup()
    {
        LastDecodeTimestamp = null;
        LastFrameDuration = null;
        HighestEndTimestamp = null;
        NeedRandomAccessPoint = true;
    }

    /// <summary>The highest presentation timestamp of the frames, or null when the track buffer is empty.</summary>
    public double? HighestPresentationTimestamp => _presentedFrames.Count == 0 ? null : _presentedFrames.Last.PresentationTimestamp;

    /// <summary>Finds the frame whose presentation interval contains the given time: the last one in presentation order, if there are several.</summary>
    public bool TryFindFrameAt(double time, out BufferedFrame frame)
    {
        PresentedFrame? found = null;
        var position = _presentedFrames.LowerBound(PresentedFrame.LastAt(time));
        while (_presentedFrames.TryMovePrevious(ref position))
        {
            var candidate = _presentedFrames[position];
            if (candidate.PresentationTimestamp + _maxFrameDuration <= time || candidate.PresentationTimestamp < found?.PresentationTimestamp)
                break;

            // The first frame in decode order, among the ones of the same presentation timestamp
            if (time < candidate.EndTimestamp)
            {
                found = candidate;
            }
        }

        if (found is { } result && _frames.TryFind(result.DecodeKey, out var framePosition))
        {
            frame = _frames[framePosition];
            return true;
        }

        frame = default;
        return false;
    }

    public void Add(BufferedFrame frame)
    {
        frame = frame with { Sequence = _nextSequence++ };
        var isLast = _frames.Count == 0 || frame.CompareTo(_frames.Last) > 0;
        _frames.Add(frame);
        _presentedFrames.Add(new PresentedFrame(frame));
        ByteCount += frame.ByteCount;
        EncryptedFrameCount += frame.Encrypted is null ? 0 : 1;
        if (frame.Duration > _maxFrameDuration)
        {
            _maxFrameDuration = frame.Duration;
            _hasRanges = _presentedFrames.Count == 1;
        }

        // The frames usually are appended at the end: the ranges and the sizes are updated without reading the other frames.
        // A frame before the start of the last range can change the other ranges
        if (_hasRanges && (_ranges.Count == 0 || frame.PresentationTimestamp >= _ranges[^1].Start))
        {
            AddToRanges(_ranges, new PresentedFrame(frame), GapTolerance);
        }
        else
        {
            _hasRanges = false;
        }

        if (!isLast)
        {
            InvalidateVideoSizes();
        }
        else if (_hasVideoSizes)
        {
            AddToVideoSizes(frame);
        }
    }

    private void AddToVideoSizes(in BufferedFrame frame)
    {
        if (_videoSizes.Count == 0 || _videoSizes[^1].Width != frame.Width || _videoSizes[^1].Height != frame.Height)
        {
            _videoSizes.Add((frame.PresentationTimestamp, frame.Width, frame.Height));
            _videoSizesSnapshot = null;
        }
    }

    private void InvalidateVideoSizes()
    {
        _videoSizes.Clear();
        _videoSizesSnapshot = null;
        _hasVideoSizes = false;
    }

    /// <summary>Removes a frame of the track buffer.</summary>
    public void Remove(BufferedFrame frame)
    {
        if (_frames.TryFind(frame, out var position))
        {
            RemoveAt(position);
        }
    }

    private SortedBlockList<BufferedFrame>.Position RemoveAt(SortedBlockList<BufferedFrame>.Position position)
    {
        var frame = _frames[position];
        ByteCount -= frame.ByteCount;
        EncryptedFrameCount -= frame.Encrypted is null ? 0 : 1;
        if (_presentedFrames.TryFind(new PresentedFrame(frame), out var presentedPosition))
        {
            _presentedFrames.RemoveAt(presentedPosition);
        }

        InvalidateRanges();
        InvalidateVideoSizes();
        return _frames.RemoveAt(position);
    }

    /// <summary>Changes the duration of a frame of the track buffer.</summary>
    public void SetDuration(BufferedFrame frame, double duration)
    {
        if (!_frames.TryFind(frame, out var position) || !_presentedFrames.TryFind(new PresentedFrame(frame), out var presentedPosition))
            return;

        frame = _frames[position] with { Duration = duration };
        _frames[position] = frame;
        _presentedFrames[presentedPosition] = new PresentedFrame(frame);
        InvalidateRanges();
    }

    private void InvalidateRanges()
    {
        _ranges.Clear();
        _hasRanges = _presentedFrames.Count == 0;
    }

    /// <summary>
    /// Removes the frames whose presentation timestamp is in [<paramref name="start"/>, <paramref name="end"/>), then the
    /// frames that follow each of them in decode order up to the next random access point (their possible decoding
    /// dependencies). Returns whether frames were removed; <paramref name="lastDecodedFrameTimestamp"/> is the presentation
    /// timestamp of the removed frame whose decode timestamp is the last decode timestamp of the track buffer, if any.
    /// </summary>
    public bool RemoveRange(double start, double end, out double? lastDecodedFrameTimestamp)
    {
        lastDecodedFrameTimestamp = null;
        if (!(start < end))
            return false;

        List<BufferedFrame>? frames = null;
        for (var position = _presentedFrames.LowerBound(PresentedFrame.FirstAt(start)); position != _presentedFrames.End; position = _presentedFrames.Next(position))
        {
            var frame = _presentedFrames[position];
            if (frame.PresentationTimestamp >= end)
                break;

            (frames ??= []).Add(frame.DecodeKey);
        }

        if (frames is null)
            return false;

        var lastSequence = -1L;
        foreach (var frame in frames)
        {
            // The frame may have been removed with a frame it depends on
            if (!_frames.TryFind(frame, out var position))
                continue;

            do
            {
                var removed = _frames[position];
                if (LastDecodeTimestamp is { } decodeTimestamp && removed.DecodeTimestamp == decodeTimestamp && removed.Sequence > lastSequence)
                {
                    lastDecodedFrameTimestamp = removed.PresentationTimestamp;
                    lastSequence = removed.Sequence;
                }

                position = RemoveAt(position);
            }
            while (position != _frames.End && !_frames[position].IsRandomAccessPoint);
        }

        return true;
    }

    /// <summary>The presentation timestamp of the first random access point at or after the given time, or null.</summary>
    public double? FindRandomAccessPointAtOrAfter(double time)
    {
        for (var position = _presentedFrames.LowerBound(PresentedFrame.FirstAt(time)); position != _presentedFrames.End; position = _presentedFrames.Next(position))
        {
            var frame = _presentedFrames[position];
            if (frame.IsRandomAccessPoint)
                return frame.PresentationTimestamp;
        }

        return null;
    }

    /// <summary>The presentation timestamp of the last random access point, in decode order, presented at or before the given time, or null.</summary>
    public double? FindRandomAccessPointAtOrBefore(double time)
    {
        var position = _frames.End;
        while (_frames.TryMovePrevious(ref position))
        {
            var frame = _frames[position];
            if (frame.IsRandomAccessPoint && frame.PresentationTimestamp <= time)
                return frame.PresentationTimestamp;
        }

        return null;
    }

    /// <summary>
    /// The track buffer ranges (https://w3c.github.io/media-source/#track-buffer-ranges): the presentation time ranges of the
    /// frames. As the specification allows (it suggests a threshold of at most twice this duration), the ranges separated
    /// by a gap smaller than the largest frame duration buffered so far are coalesced: the timestamps of the byte streams
    /// are rounded, so the end of a frame rarely is the exact start of the next one. The span is valid until the frames change.
    /// </summary>
    public ReadOnlySpan<MediaTimeRange> Ranges
    {
        get
        {
            if (!_hasRanges)
            {
                _ranges.Clear();
                foreach (var frame in _presentedFrames)
                {
                    AddToRanges(_ranges, frame, GapTolerance);
                }

                _hasRanges = true;
            }

            return CollectionsMarshal.AsSpan(_ranges);
        }
    }

    /// <summary>Adds a frame that is not presented before the start of the last range to the ranges.</summary>
    private static void AddToRanges(List<MediaTimeRange> ranges, PresentedFrame frame, double gapTolerance)
    {
        if (ranges.Count > 0 && frame.PresentationTimestamp - ranges[^1].End < gapTolerance)
        {
            ranges[^1] = new MediaTimeRange(ranges[^1].Start, Math.Max(ranges[^1].End, frame.EndTimestamp));
        }
        else
        {
            ranges.Add(new MediaTimeRange(frame.PresentationTimestamp, frame.EndTimestamp));
        }
    }

    /// <summary>The positions of the media timeline where the size of the frames, in decode order, changes.</summary>
    public (double Time, int Width, int Height)[] VideoSizes
    {
        get
        {
            if (!_hasVideoSizes)
            {
                foreach (var frame in _frames)
                {
                    AddToVideoSizes(frame);
                }

                _hasVideoSizes = true;
            }

            return _videoSizesSnapshot ??= [.. _videoSizes];
        }
    }

    /// <summary>
    /// Decrypts the frames whose key is available (https://w3c.github.io/encrypted-media/#attempt-to-decrypt): a decrypted
    /// frame is a clear frame, and its data is released (the library does not decode the coded frames). Returns false when
    /// the encryption of a frame does not match its data (the media data is corrupted).
    /// </summary>
    /// <param name="keys">The usable keys of the <c>MediaKeys</c> of the media element.</param>
    /// <param name="changed">Whether frames were decrypted.</param>
    public bool DecryptFrames(MediaKeysDecryptionKeys keys, out bool changed)
    {
        changed = false;
        if (EncryptedFrameCount == 0)
            return true;

        for (var position = _frames.LowerBound(default(BufferedFrame) with { DecodeTimestamp = double.NegativeInfinity }); position != _frames.End; position = _frames.Next(position))
        {
            var frame = _frames[position];
            if (frame.Encrypted is not { } encrypted || keys.FindKey(encrypted.Encryption.KeyId.Span) is not { } key)
                continue;

            if (!MediaSampleDecryptor.TryDecrypt(encrypted.Encryption, key, encrypted.Data, encrypted.Data))
                return false;

            _frames[position] = frame with { Encrypted = null };
            EncryptedFrameCount--;
            changed = true;
        }

        return true;
    }

    /// <summary>The presentation time ranges of the frames that wait for their key, coalesced as the track buffer ranges.</summary>
    public MediaTimeRange[] GetEncryptedRanges()
    {
        if (EncryptedFrameCount == 0)
            return [];

        var ranges = new List<MediaTimeRange>(EncryptedFrameCount);
        foreach (var frame in _frames)
        {
            if (frame.Encrypted is not null)
            {
                ranges.Add(new MediaTimeRange(frame.PresentationTimestamp, frame.EndTimestamp));
            }
        }

        ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
        var fudge = GapTolerance;
        var merged = new List<MediaTimeRange>(ranges.Count);
        foreach (var range in ranges)
        {
            if (merged.Count > 0 && range.Start - merged[^1].End < fudge)
            {
                merged[^1] = new MediaTimeRange(merged[^1].Start, Math.Max(merged[^1].End, range.End));
            }
            else
            {
                merged.Add(range);
            }
        }

        return [.. merged];
    }

    /// <summary>The end time of the last range, or 0 when the track buffer is empty.</summary>
    public double HighestEndTime => Ranges is { Length: > 0 } ranges ? ranges[^1].End : 0;
}

/// <summary>The key of a coded frame in the presentation order of its track buffer.</summary>
internal readonly record struct PresentedFrame(double PresentationTimestamp, double EndTimestamp, double DecodeTimestamp, long Sequence, bool IsRandomAccessPoint) : IComparable<PresentedFrame>
{
    public PresentedFrame(BufferedFrame frame)
        : this(frame.PresentationTimestamp, frame.EndTimestamp, frame.DecodeTimestamp, frame.Sequence, frame.IsRandomAccessPoint)
    {
    }

    /// <summary>The key of the frame in the decode order.</summary>
    public BufferedFrame DecodeKey => default(BufferedFrame) with { DecodeTimestamp = DecodeTimestamp, Sequence = Sequence };

    /// <summary>A key before the frames of a presentation timestamp.</summary>
    public static PresentedFrame FirstAt(double time) => new(time, time, double.NegativeInfinity, -1, IsRandomAccessPoint: false);

    /// <summary>A key after the frames of a presentation timestamp.</summary>
    public static PresentedFrame LastAt(double time) => new(time, time, double.PositiveInfinity, long.MaxValue, IsRandomAccessPoint: false);

    /// <summary>Compares the presentation order, then the decode order.</summary>
    public int CompareTo(PresentedFrame other)
    {
        var result = PresentationTimestamp.CompareTo(other.PresentationTimestamp);
        if (result == 0)
        {
            result = DecodeTimestamp.CompareTo(other.DecodeTimestamp);
        }

        return result != 0 ? result : Sequence.CompareTo(other.Sequence);
    }

    public static bool operator <(PresentedFrame left, PresentedFrame right) => left.CompareTo(right) < 0;

    public static bool operator <=(PresentedFrame left, PresentedFrame right) => left.CompareTo(right) <= 0;

    public static bool operator >(PresentedFrame left, PresentedFrame right) => left.CompareTo(right) > 0;

    public static bool operator >=(PresentedFrame left, PresentedFrame right) => left.CompareTo(right) >= 0;
}

/// <summary>Operations on normalized lists of time ranges.</summary>
internal static class MediaTimeRanges
{
    public static MediaTimeRange[] Intersect(ReadOnlySpan<MediaTimeRange> first, ReadOnlySpan<MediaTimeRange> second)
    {
        var result = new List<MediaTimeRange>();
        var i = 0;
        var j = 0;
        while (i < first.Length && j < second.Length)
        {
            var start = Math.Max(first[i].Start, second[j].Start);
            var end = Math.Min(first[i].End, second[j].End);
            if (start < end)
            {
                result.Add(new MediaTimeRange(start, end));
            }

            if (first[i].End < second[j].End)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return [.. result];
    }

    /// <summary>Returns the parts of the ranges of <paramref name="first"/> that are not in <paramref name="second"/>.</summary>
    public static MediaTimeRange[] Subtract(ReadOnlySpan<MediaTimeRange> first, ReadOnlySpan<MediaTimeRange> second)
    {
        var result = new List<MediaTimeRange>();
        var index = 0;
        foreach (var range in first)
        {
            // The ranges that end before this one starts also end before the next ones
            while (index < second.Length && second[index].End <= range.Start)
            {
                index++;
            }

            var start = range.Start;
            for (var i = index; i < second.Length && second[i].Start < range.End; i++)
            {
                var other = second[i];
                if (other.Start > start)
                {
                    result.Add(new MediaTimeRange(start, other.Start));
                }

                start = Math.Max(start, other.End);
            }

            if (start < range.End)
            {
                result.Add(new MediaTimeRange(start, range.End));
            }
        }

        return [.. result];
    }

    public static bool AreEqual(ReadOnlySpan<MediaTimeRange> first, ReadOnlySpan<MediaTimeRange> second) => first.SequenceEqual(second);

    /// <summary>Returns the range that contains the given time (its end included), or null.</summary>
    public static MediaTimeRange? Find(ReadOnlySpan<MediaTimeRange> ranges, double time)
    {
        foreach (var range in ranges)
        {
            if (time >= range.Start && time <= range.End)
                return range;
        }

        return null;
    }
}
