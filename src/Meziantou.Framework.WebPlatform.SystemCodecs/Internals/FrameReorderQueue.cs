using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>
/// Sorts the frames of a decoder that outputs them in decoding order: WebCodecs outputs them in presentation order. A
/// frame waits until the decoder has output <see cref="Window"/> later frames (the number of frames that can precede a
/// frame in decoding order and follow it in presentation order), a key frame, or a flush.
/// </summary>
internal sealed class FrameReorderQueue(bool mayReorder)
{
    private readonly List<VideoFrame> _pending = [];

    /// <summary>Gets or sets the number of frames that a frame waits for: 0 when the stream has no reordering.</summary>
    public int Window { get; set; } = mayReorder ? 16 : 0;

    public List<VideoFrame> Push(List<VideoFrame> frames, bool isKeyFrame, bool flush)
    {
        var result = new List<VideoFrame>();
        if (isKeyFrame || flush)
        {
            // The frames that precede a key frame in decoding order precede it in presentation order
            var keyFrameCount = isKeyFrame && !flush ? Math.Min(frames.Count, 1) : 0;
            _pending.AddRange(frames[..^keyFrameCount]);
            Drain(result, 0);
            _pending.AddRange(frames[^keyFrameCount..]);
            if (flush)
            {
                Drain(result, 0);
            }
            else
            {
                Drain(result, Window);
            }

            return result;
        }

        _pending.AddRange(frames);
        Drain(result, Window);
        return result;
    }

    public void Clear()
    {
        foreach (var frame in _pending)
        {
            frame.Close();
        }

        _pending.Clear();
    }

    private void Drain(List<VideoFrame> result, int keep)
    {
        if (_pending.Count <= keep)
            return;

        _pending.Sort(static (left, right) => left.Timestamp.CompareTo(right.Timestamp));
        var count = _pending.Count - keep;
        result.AddRange(_pending.GetRange(0, count));
        _pending.RemoveRange(0, count);
    }
}
