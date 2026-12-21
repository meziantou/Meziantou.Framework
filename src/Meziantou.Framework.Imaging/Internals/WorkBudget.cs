namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Bounds the work that an input makes the library repeat: scans that visit every block of a frame again, transforms that
/// process the whole image again, items that are read once per use, loops that consume no input. The limits of
/// <see cref="ImageResourceLimits"/> bound the pixels and the bytes, not how often a few bytes can ask to process them.
/// </summary>
/// <remarks>
/// <para>
/// A unit is about one nanosecond of one core: a sample visited by a simple loop costs one, an empty 8x8 block about ten.
/// The input is allowed <see cref="MinimumAllowance"/> units, plus <see cref="UnitsPerPixel"/> for each pixel charged to the
/// <see cref="InputResourceTracker"/> (displayed, poster and hidden), plus what the codec adds for the work that the encoded
/// bytes justify (<see cref="AddAllowance"/>).
/// </para>
/// <para>
/// Only repeated work is charged, never the ordinary decoding of the samples, so that the files of real encoders stay far
/// below the budget. The charges are sums of counts that come from the file: the same input is accepted or rejected on
/// every machine, whatever the number of workers.
/// </para>
/// </remarks>
internal sealed class WorkBudget
{
    /// <summary>The units every input may use, whatever its size: small images with unusual but valid structures fit in it.</summary>
    public const long MinimumAllowance = 1L << 28;

    /// <summary>The units each pixel of the input adds to the allowance.</summary>
    public const long UnitsPerPixel = 256;

    private readonly long _initialAllowance;
    private long _allowance;
    private long _used;

    // The largest use beyond what was added to the initial allowance
    private long _peak;

    public WorkBudget()
        : this(MinimumAllowance)
    {
    }

    private WorkBudget(long allowance)
    {
        _initialAllowance = allowance;
        _allowance = allowance;
    }

    /// <summary>Gets the units the input may use.</summary>
    public long Allowance => Volatile.Read(ref _allowance);

    /// <summary>Gets the units charged so far.</summary>
    public long Used => Volatile.Read(ref _used);

    /// <summary>Adds the allowance of pixels that the input declares and that are charged to its limits.</summary>
    /// <param name="count">The number of pixels (non-negative).</param>
    public void AddPixels(long count) => AddAllowance(count > long.MaxValue / UnitsPerPixel ? long.MaxValue : count * UnitsPerPixel);

    /// <summary>Adds units to the allowance, for the work that the encoded bytes of the input justify.</summary>
    /// <param name="units">The number of units (non-negative).</param>
    public void AddAllowance(long units)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(units);
        _ = AddSaturating(ref _allowance, units);
    }

    /// <summary>Charges repeated work before it is done. Thread-safe.</summary>
    /// <param name="units">The number of units (non-negative).</param>
    /// <exception cref="ImageResourceLimitException">The work is out of proportion to the pixels and the bytes of the input.</exception>
    public void Charge(long units)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(units);
        var used = AddSaturating(ref _used, units);
        var allowance = Allowance;
        var peak = used - (allowance - _initialAllowance);
        var current = Volatile.Read(ref _peak);
        while (peak > current)
        {
            var previous = Interlocked.CompareExchange(ref _peak, peak, current);
            if (previous == current)
                break;

            current = previous;
        }

        if (used > allowance)
            throw CreateException();
    }

    /// <summary>
    /// Creates the budget of a part of the input that a worker processes before its turn, such as a tile: what is left of this
    /// one. <see cref="TryCommit"/> adds the part to this budget in its turn, so that the parts are accepted or rejected as if
    /// they were processed one after the other.
    /// </summary>
    public WorkBudget CreatePart() => new(Math.Max(0, Allowance - Used));

    /// <summary>Adds what a part (<see cref="CreatePart"/>) used, and what was added to its allowance, when its turn comes.</summary>
    /// <param name="part">The budget of the part, whose processing ended, successfully or not.</param>
    /// <returns>
    /// <see langword="false"/> when the part was rejected with what was left when it was created, but would not be with what is
    /// left now: nothing is added, and the part must be processed again with this budget.
    /// </returns>
    /// <exception cref="ImageResourceLimitException">The part uses more than what is left.</exception>
    public bool TryCommit(WorkBudget part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (part._peak > Allowance - Used)
            throw CreateException();

        if (part._peak > part._initialAllowance)
            return false;

        AddAllowance(part.Allowance - part._initialAllowance);
        Charge(part.Used);
        return true;
    }

    private static ImageResourceLimitException CreateException() => new("The input repeats far more processing than its pixels and its encoded bytes justify.");

    private static long AddSaturating(ref long location, long value)
    {
        var current = Volatile.Read(ref location);
        while (true)
        {
            var sum = value > long.MaxValue - current ? long.MaxValue : current + value;
            var previous = Interlocked.CompareExchange(ref location, sum, current);
            if (previous == current)
                return sum;

            current = previous;
        }
    }
}
