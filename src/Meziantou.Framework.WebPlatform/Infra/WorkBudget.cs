using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// The work that a long operation may still do, in units that the operation chooses (e.g. the operations of the shaders of a
/// draw call). An operation charges its work as it does it: each <see cref="ChunkSize"/> units, the budget checks whether the
/// operation must be interrupted, and it throws once the work exceeds the budget. It is used by one thread.
/// </summary>
/// <param name="budget">The work the operation may do.</param>
/// <param name="checkInterrupt">Throws when the operation must stop (<see cref="Scripting.RunningScript.InterruptCheck"/>), or null.</param>
internal sealed class WorkBudget(long budget, Action? checkInterrupt)
{
    /// <summary>The work between two checks of the interruption.</summary>
    public const int ChunkSize = 4096;

    // The work of the budget that is not in the current chunk
    private long _reserve = budget;
    private long _chunk;

    /// <summary>The work that can still be charged; negative once the budget is exceeded.</summary>
    public long Remaining => _reserve + _chunk;

    /// <summary>Charges work to the budget.</summary>
    /// <exception cref="WorkBudgetExceededException">The budget is exceeded.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Charge(long work)
    {
        _chunk -= work;
        if (_chunk < 0)
        {
            BeginChunk();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void BeginChunk()
    {
        _reserve += _chunk;
        _chunk = 0;
        if (_reserve < 0)
            throw new WorkBudgetExceededException();

        _chunk = Math.Min(_reserve, ChunkSize);
        _reserve -= _chunk;
        checkInterrupt?.Invoke();
    }
}

/// <summary>The exception thrown when an operation does more work than its <see cref="WorkBudget"/>.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal signal of the operation")]
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "The operation that owns the budget catches it")]
internal sealed class WorkBudgetExceededException() : Exception("The operation did more work than its budget.");
