using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Id3v2;

/// <summary>
/// The number of bytes the compressed frames of a tag can still inflate to.
/// </summary>
/// <remarks>
/// A few bytes of zlib data can inflate to gigabytes, so the output of one frame is bounded like any other record. A tag holds
/// thousands of frames, all in memory at the same time, so their total is bounded as well. The frames above a limit cannot be
/// decoded. What they inflated before reaching it counts too: it bounds the time as well as the memory.
/// </remarks>
internal sealed class InflateBudget(int tagSize)
{
    private const long MinimumTotalSize = 32 * 1024 * 1024;

    private long _remaining = Math.Max(MinimumTotalSize, 4L * tagSize);

    /// <summary>Gets the largest size the next frame can inflate to.</summary>
    public long MaxFrameSize => Math.Min(StreamHelpers.MaxRecordDataSize, _remaining);

    public void Consume(long size) => _remaining -= Math.Min(size, _remaining);
}
