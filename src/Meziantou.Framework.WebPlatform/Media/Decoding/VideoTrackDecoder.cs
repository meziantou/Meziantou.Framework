using Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Media.Decoding;

/// <summary>The packets of a track, in decoding order, from a position the reader can move to (<see cref="Seek"/>).</summary>
internal interface IMediaPacketSource
{
    MediaDemuxerReadStatus TryReadPacket(out MediaDemuxedPacket packet);

    /// <summary>Moves the read position to the last key packet at or before a time, in microseconds.</summary>
    /// <returns>False when the packets of the time are not available yet.</returns>
    bool Seek(long timestamp);
}

/// <summary>An <see cref="IMediaPacketSource"/> that reads a track of a <see cref="MediaDemuxer"/>.</summary>
internal sealed class DemuxerPacketSource(MediaDemuxerTrackReader reader) : IMediaPacketSource
{
    /// <exception cref="InvalidDataException">The resource is invalid from the next packet on.</exception>
    public MediaDemuxerReadStatus TryReadPacket(out MediaDemuxedPacket packet)
    {
        var status = reader.TryReadPacket(out packet);
        if (status is MediaDemuxerReadStatus.Error)
            throw new InvalidDataException(reader.Error ?? "The media resource is invalid");

        return status;
    }

    public bool Seek(long timestamp) => reader.Seek(timestamp);
}

/// <summary>
/// Decodes the video track of a media element: it gives the frame at a time of the media timeline, decoding the packets in
/// advance only as far as needed, and restarts from the preceding key frame when the time moves backwards or far ahead.
/// </summary>
internal sealed class VideoTrackDecoder : IDisposable
{
    // A time this far after the last decoded frame is reached faster from its preceding key frame than by decoding every packet
    private const long RestartDistance = 2_000_000;

    // The packets decoded by one call at most, so that a broken stream does not block the event loop
    private const int MaxPacketsPerCall = 1000;

    private readonly IMediaPacketSource _source;
    private readonly MediaVideoDecoder _decoder;
    private readonly List<VideoFrame> _pending = [];
    private MediaVideoFrame? _current;
    private long _currentTimestamp = long.MinValue;
    private long _decodedUntil;
    private bool _endOfStream;
    private bool _restarted = true;

    public VideoTrackDecoder(IMediaPacketSource source, MediaVideoDecoder decoder)
    {
        _source = source;
        _decoder = decoder;
    }

    /// <summary>Gets the number of frames displayed or dropped (<c>totalVideoFrames</c>).</summary>
    public long TotalFrames { get; private set; }

    /// <summary>Gets the number of frames dropped during the playback, because a later frame was due when they were decoded (<c>droppedVideoFrames</c>).</summary>
    public long DroppedFrames { get; private set; }

    /// <summary>Returns the frame to display at a time, in microseconds: the last frame whose timestamp is not after the time, or the first frame of the video before it starts.</summary>
    /// <exception cref="Exception">The decoder failed.</exception>
    public MediaVideoFrame? GetFrame(long time)
    {
        if (time < _currentTimestamp || time > _decodedUntil + RestartDistance)
        {
            Restart(time);
        }

        var budget = MaxPacketsPerCall;
        while (!_endOfStream && !HasFrameAfter(time) && budget-- > 0)
        {
            var status = _source.TryReadPacket(out var packet);
            if (status is MediaDemuxerReadStatus.NeedMoreData)
                break;

            if (status is MediaDemuxerReadStatus.EndOfStream)
            {
                AddFrames(_decoder.Flush());
                _endOfStream = true;
                break;
            }

            var chunk = new EncodedVideoChunk(new EncodedVideoChunkInit
            {
                Type = packet.IsKey ? EncodedVideoChunkType.Key : EncodedVideoChunkType.Delta,
                Timestamp = packet.Timestamp,
                Duration = packet.Duration > 0 ? (ulong)packet.Duration : null,
                Data = packet.Data,
            });
            AddFrames(_decoder.Decode(chunk));

            // The packets between a key frame and the time can be numerous: their frames are not kept
            DropLateFrames(time);
        }

        DropLateFrames(time);
        if (_pending.Count > 0 && (_pending[0].Timestamp <= time || _current is null))
        {
            var frame = _pending[0];
            _pending.RemoveAt(0);
            if (frame.GetVisibleRgba() is var (width, height, rgba) && width > 0 && height > 0)
            {
                _current = new MediaVideoFrame(width, height, rgba);
                _currentTimestamp = frame.Timestamp;
                TotalFrames++;
                _restarted = false;
            }

            frame.Close();
        }

        return _current;
    }

    private bool HasFrameAfter(long time) => _pending.Count > 0 && _pending[^1].Timestamp > time;

    /// <summary>Closes the frames that are followed by another frame due at a time: they are never displayed.</summary>
    private void DropLateFrames(long time)
    {
        var count = _pending.FindLastIndex(frame => frame.Timestamp <= time);
        if (count <= 0)
            return;

        for (var i = 0; i < count; i++)
        {
            _pending[i].Close();
            if (!_restarted)
            {
                TotalFrames++;
                DroppedFrames++;
            }
        }

        _pending.RemoveRange(0, count);
    }

    private void AddFrames(IReadOnlyList<VideoFrame> frames)
    {
        foreach (var frame in frames)
        {
            // The frames are in presentation order, except after a reset of some decoders
            var index = _pending.Count;
            while (index > 0 && _pending[index - 1].Timestamp > frame.Timestamp)
            {
                index--;
            }

            _pending.Insert(index, frame);
            _decodedUntil = Math.Max(_decodedUntil, frame.Timestamp);
        }
    }

    /// <summary>Restarts the decoding at the last key frame at or before a time.</summary>
    private void Restart(long time)
    {
        if (!_source.Seek(time))
            return;

        ClosePending();
        _decoder.Reset();
        _endOfStream = false;
        _restarted = true;
        _currentTimestamp = long.MinValue;
        _decodedUntil = time;
    }

    private void ClosePending()
    {
        foreach (var frame in _pending)
        {
            frame.Close();
        }

        _pending.Clear();
    }

    public void Dispose()
    {
        ClosePending();
        _decoder.Dispose();
    }
}
