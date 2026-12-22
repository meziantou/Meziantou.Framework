namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Incremental accounting of the per-input limits of <see cref="ImageResourceLimits"/>: frames
/// processed (displayed frames and the poster), cumulative displayed pixels, encoded bytes consumed, and decompressed or
/// retained metadata bytes. Codecs charge <em>before</em> allocating or consuming, so a limit is reported with
/// <see cref="ImageResourceLimitException"/> and never turned into a truncated result. One tracker serves one input (an
/// eager load, an identify call or a reader).
/// </summary>
[SuppressMessage("Design", "MA0182:Unused internal type", Justification = "Shared codec infrastructure; consumed by the codecs and covered by unit tests.")]
internal sealed class InputResourceTracker
{
    public InputResourceTracker(ImageResourceLimits limits)
        : this(limits, new WorkBudget())
    {
    }

    /// <summary>Initializes a tracker that shares the work budget of another one: the tracker of a datastream embedded in an input, or of a worker.</summary>
    public InputResourceTracker(ImageResourceLimits limits, WorkBudget work)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(work);
        Limits = limits;
        Work = work;
    }

    public ImageResourceLimits Limits { get; }

    /// <summary>Gets the budget of the work the input repeats. The pixels charged to this tracker add to its allowance.</summary>
    public WorkBudget Work { get; }

    /// <summary>Gets the number of frames (displayed frames and poster) charged so far.</summary>
    public int Frames { get; private set; }

    /// <summary>Gets the cumulative number of displayed pixels charged so far.</summary>
    public long TotalPixels { get; private set; }

    /// <summary>Gets the number of encoded bytes charged so far.</summary>
    public long EncodedBytes { get; private set; }

    /// <summary>Gets the number of metadata bytes charged so far.</summary>
    public long MetadataBytes { get; private set; }

    /// <summary>Charges one frame of the canvas size before it is produced.</summary>
    /// <param name="canvas">The canvas size (positive, already validated against the canvas limits).</param>
    /// <param name="isPoster"><see langword="true"/> for a separate poster: it counts toward <see cref="ImageResourceLimits.MaxFrames"/> but is not a displayed frame.</param>
    /// <exception cref="ImageResourceLimitException">A limit is exceeded; the counters are unchanged.</exception>
    public void ChargeFrame(Size canvas, bool isPoster = false)
    {
        var frames = Frames + 1L;
        if (frames > Limits.MaxFrames)
            throw new ImageResourceLimitException(ImageResourceLimitKind.Frames, Limits.MaxFrames, frames);

        var totalPixels = TotalPixels;
        if (!isPoster)
        {
            totalPixels = Charge(totalPixels, canvas.Area, Limits.MaxTotalPixels, ImageResourceLimitKind.TotalPixels);
        }

        Frames = (int)frames;
        TotalPixels = totalPixels;
        Work.AddPixels(canvas.Area);
    }

    /// <summary>
    /// Charges one frame traversed by a full-scan identification: it counts toward
    /// <see cref="ImageResourceLimits.MaxFrames"/>, but no pixel is produced, so <see cref="TotalPixels"/> is unchanged.
    /// </summary>
    /// <exception cref="ImageResourceLimitException">The frame limit is exceeded; the counters are unchanged.</exception>
    public void ChargeScannedFrame()
    {
        var frames = Frames + 1L;
        if (frames > Limits.MaxFrames)
            throw new ImageResourceLimitException(ImageResourceLimitKind.Frames, Limits.MaxFrames, frames);

        Frames = (int)frames;
    }

    /// <summary>
    /// Charges the pixels of a frame that is decoded but not displayed, such as a frame of a video bitstream that only serves
    /// as a reference: they count toward <see cref="ImageResourceLimits.MaxTotalPixels"/>, since a few bytes can describe a
    /// large frame, but no frame is counted.
    /// </summary>
    /// <param name="count">The number of pixels (non-negative).</param>
    /// <exception cref="ImageResourceLimitException">The limit is exceeded; the counter is unchanged.</exception>
    public void ChargeHiddenPixels(long count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        TotalPixels = Charge(TotalPixels, count, Limits.MaxTotalPixels, ImageResourceLimitKind.TotalPixels);
        Work.AddPixels(count);
    }

    /// <summary>
    /// Charges the hidden pixels and the work of a part of the input that a worker processed with a tracker of its own, whose
    /// budget is a part of the one of this tracker (<see cref="WorkBudget.CreatePart"/>), when its turn comes.
    /// </summary>
    /// <param name="part">The tracker of the part.</param>
    /// <returns><see langword="false"/> when the part must be processed again with this tracker (<see cref="WorkBudget.TryCommit"/>); nothing is charged.</returns>
    /// <exception cref="ImageResourceLimitException">A limit is exceeded; the counter is unchanged.</exception>
    public bool TryCommit(InputResourceTracker part)
    {
        ArgumentNullException.ThrowIfNull(part);

        // The pixels are already in the allowance of the part
        var totalPixels = Charge(TotalPixels, part.TotalPixels, Limits.MaxTotalPixels, ImageResourceLimitKind.TotalPixels);
        if (!Work.TryCommit(part.Work))
            return false;

        TotalPixels = totalPixels;
        return true;
    }

    /// <summary>Charges encoded bytes before they are consumed.</summary>
    /// <param name="count">The number of bytes (non-negative).</param>
    /// <exception cref="ImageResourceLimitException">The limit is exceeded; the counter is unchanged.</exception>
    public void ChargeEncodedBytes(long count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        EncodedBytes = Charge(EncodedBytes, count, Limits.MaxEncodedBytes, ImageResourceLimitKind.EncodedBytes);
    }

    /// <summary>Charges decompressed or retained metadata bytes before they are produced.</summary>
    /// <param name="count">The number of bytes (non-negative).</param>
    /// <exception cref="ImageResourceLimitException">The limit is exceeded; the counter is unchanged.</exception>
    public void ChargeMetadataBytes(long count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        MetadataBytes = Charge(MetadataBytes, count, Limits.MaxMetadataBytes, ImageResourceLimitKind.MetadataBytes);
    }

    /// <summary>
    /// Checks that metadata bytes fit the remaining metadata budget, without charging them: a codec bounds a payload with it
    /// before buffering, and charges what it retains or decompresses later.
    /// </summary>
    /// <param name="count">The number of bytes (non-negative).</param>
    /// <exception cref="ImageResourceLimitException">The limit would be exceeded; the counter is unchanged.</exception>
    public void EnsureMetadataBytesAvailable(long count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        _ = Charge(MetadataBytes, count, Limits.MaxMetadataBytes, ImageResourceLimitKind.MetadataBytes);
    }

    private static long Charge(long current, long count, long limit, ImageResourceLimitKind kind)
    {
        // Saturating addition: the requested value is reported even when it would overflow
        var requested = count > long.MaxValue - current ? long.MaxValue : current + count;
        if (requested > limit)
            throw new ImageResourceLimitException(kind, limit, requested);

        return requested;
    }
}
