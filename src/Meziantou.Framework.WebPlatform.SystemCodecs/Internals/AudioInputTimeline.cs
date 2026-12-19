using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>
/// Follows the timestamps of the chunks given to an audio decoder. The decoders give the time of their outputs from the
/// number of samples decoded since the first chunk, which is exact while the chunks follow each other; a chunk that does not
/// start where the previous one ends (a gap, or a jump back) starts a new timeline: the decoder outputs what it holds, then
/// takes the time of the chunk.
/// </summary>
internal sealed class AudioInputTimeline
{
    /// <summary>The difference between the end of a chunk and the start of the next one that is a discontinuity, in microseconds.</summary>
    private const long Tolerance = 2000;

    private long? _expectedTimestamp;

    /// <summary>Returns whether a chunk does not follow the previous one. A chunk after a chunk without duration always follows it.</summary>
    public bool IsDiscontinuity(EncodedAudioChunk chunk) => _expectedTimestamp is { } expected && Math.Abs(chunk.Timestamp - expected) > Tolerance;

    /// <summary>Records a chunk given to the decoder.</summary>
    public void Add(EncodedAudioChunk chunk) => _expectedTimestamp = chunk.Duration is { } duration ? chunk.Timestamp + (long)Math.Min(duration, long.MaxValue / 2) : null;

    public void Reset() => _expectedTimestamp = null;
}
