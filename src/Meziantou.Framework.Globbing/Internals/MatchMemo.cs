using System.Buffers;

namespace Meziantou.Framework.Globbing.Internals;

/// <summary>
///     Records the (item, position) pairs that a backtracking matcher already tried, so that each pair is tried once and
///     the cost stays polynomial. The pairs never have to be tried again: the first try either succeeded, which ends the
///     match, or failed.
/// </summary>
/// <remarks>
///     It is for the matchers that reach the items in any order, such as the alternations of a path segment. The '**' are
///     tried at positions that only move forward, so they use <see cref="WildcardProgress"/> instead.
/// </remarks>
internal readonly ref struct MatchMemo : IDisposable
{
    /// <summary>The number of 64-bit words of the buffer that the callers allocate on the stack.</summary>
    public const int StackWordCount = 16;

    private readonly Span<ulong> _bits;
    private readonly int _positionCount;
    private readonly ulong[]? _rented;

    /// <param name="itemCount">The number of items, such as the instructions of an alternation.</param>
    /// <param name="positionCount">The number of positions in the path.</param>
    /// <param name="buffer">The buffer to use when it is large enough. Its content is overwritten.</param>
    public MatchMemo(int itemCount, int positionCount, Span<ulong> buffer)
    {
        _positionCount = positionCount;

        // The product does not fit in an int for a long pattern and a long path
        var wordCount = checked((int)((((long)itemCount * positionCount) + 63) / 64));
        if (wordCount > buffer.Length)
        {
            _rented = ArrayPool<ulong>.Shared.Rent(wordCount);
            buffer = _rented;
        }

        _bits = buffer[..wordCount];
        _bits.Clear();
    }

    /// <summary>Records the pair, and returns whether it was not recorded yet.</summary>
    public bool TryVisit(int item, int position)
    {
        var bit = ((long)item * _positionCount) + position;
        ref var word = ref _bits[(int)(bit >> 6)];
        var mask = 1UL << (int)(bit & 63);
        if ((word & mask) != 0)
            return false;

        word |= mask;
        return true;
    }

    public void Dispose()
    {
        if (_rented is not null)
        {
            ArrayPool<ulong>.Shared.Return(_rented);
        }
    }
}
