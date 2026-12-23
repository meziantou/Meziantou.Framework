namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// The number of shader statements that the commands can still run, shared by the threads that run them. The other work of the
/// commands (the copies, the clears, the vertices, the primitives, the pixels) counts as statements too. The budget is also
/// where a command buffer is interrupted: the reservations check whether the script that submitted it must stop.
/// </summary>
/// <param name="remaining">The number of statements.</param>
/// <param name="checkInterrupt">Throws when the commands must stop, or null. It is called by the thread of the commands only.</param>
internal sealed class ShaderBudget(long remaining, Action? checkInterrupt = null)
{
    /// <summary>The number of statements an execution reserves at once, when the budget has them.</summary>
    private const long Chunk = 65536;

    /// <summary>The bytes that a copy or a clear moves in about the time of a statement.</summary>
    private const int BytesPerStep = 512;

    private long _remaining = remaining;
    private long _uncheckedSteps;
    private volatile bool _isStopped;

    /// <summary>
    /// Reserves at least <paramref name="needed"/> statements (up to <see cref="Chunk"/> when the budget has them) and returns
    /// their number, or throws when the budget has fewer than <paramref name="needed"/> statements left.
    /// </summary>
    public long Reserve(long needed, bool isHelperThread)
    {
        if (_isStopped)
            throw new ShaderStoppedException();

        if (!isHelperThread)
        {
            checkInterrupt?.Invoke();
        }

        return Take(needed, Math.Max(needed, Chunk));
    }

    /// <summary>Counts work of the thread of the commands that is not run by a shader.</summary>
    public void Charge(long steps)
    {
        Take(steps, steps);
        _uncheckedSteps += steps;
        if (_uncheckedSteps >= Chunk)
        {
            _uncheckedSteps = 0;
            checkInterrupt?.Invoke();
        }
    }

    /// <summary>Counts the copy or the clear of bytes.</summary>
    public void ChargeBytes(long count) => Charge((count / BytesPerStep) + 1);

    /// <summary>Checks whether the commands must stop. It is called by the thread of the commands, while it waits for the helpers.</summary>
    public void CheckInterrupt() => checkInterrupt?.Invoke();

    /// <summary>Stops the threads at their next reservation: the commands failed on one of them.</summary>
    public void Stop() => _isStopped = true;

    private long Take(long minimum, long maximum)
    {
        while (true)
        {
            var current = Volatile.Read(ref _remaining);
            if (current < minimum)
                throw new ShaderBudgetExceededException("The shader ran too many statements (the device is lost, as a GPU watchdog would do).");

            var taken = Math.Min(maximum, current);
            if (Interlocked.CompareExchange(ref _remaining, current - taken, current) == current)
                return taken;
        }
    }

    /// <summary>Returns statements reserved by <see cref="Reserve"/> that were not run.</summary>
    public void Release(long unused)
    {
        if (unused > 0)
        {
            Interlocked.Add(ref _remaining, unused);
        }
    }
}
