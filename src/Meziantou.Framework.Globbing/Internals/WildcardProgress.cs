using System.Buffers;
using System.Diagnostics;

namespace Meziantou.Framework.Globbing.Internals;

/// <summary>
///     Records how far each segment that matches several path segments, such as a '**', was tried without success, so that
///     the matcher reads each path segment once per such segment of the pattern.
/// </summary>
/// <remarks>
///     <para>
///         The segments between two '**' consume a fixed number of path segments, so the matcher reaches a given '**' from
///         positions that only move forward. A '**' tries the rest of the pattern at every position up to the one that
///         stops it: the end of the path, or a name starting with a dot that it cannot consume. Reaching it again before
///         that position fails too, so a single position per '**' replaces the set of the positions already tried.
///     </para>
///     <para>
///         A '**' that is stopped by a name starting with a dot does not make the earlier ones useless: the segments
///         between them can consume that name, as in '**/x/{.b,x}/**/c'.
///     </para>
///     <para>The default value records nothing, for the patterns where nothing is tried twice.</para>
/// </remarks>
internal readonly ref struct WildcardProgress : IDisposable
{
    /// <summary>The number of items of the buffer that the callers allocate on the stack.</summary>
    public const int StackSegmentCount = 8;

    // For each segment of the pattern, int.MaxValue minus the value of PathReader.RemainingLength up to which it was
    // tried. This length decreases while the path is read, and 0 stands for a segment that was not tried.
    private readonly Span<int> _positions;
    private readonly int[]? _rented;

    /// <param name="segmentCount">The number of segments of the pattern.</param>
    /// <param name="buffer">The buffer to use when it is large enough. It must only hold zeros.</param>
    public WildcardProgress(int segmentCount, Span<int> buffer)
    {
        if (segmentCount > buffer.Length)
        {
            _rented = ArrayPool<int>.Shared.Rent(segmentCount);
            buffer = _rented;
            buffer[..segmentCount].Clear();
        }

        _positions = buffer[..segmentCount];
    }

    public bool IsEnabled => !_positions.IsEmpty;

    /// <summary>Whether the segment of the pattern was already tried, without success, from this position.</summary>
    public bool IsTried(int segmentIndex, int remainingLength)
    {
        return !_positions.IsEmpty && int.MaxValue - remainingLength <= _positions[segmentIndex];
    }

    /// <summary>Records that the segment of the pattern does not match from any position up to this one, included.</summary>
    public void SetTried(int segmentIndex, int remainingLength)
    {
        if (!_positions.IsEmpty)
        {
            Debug.Assert(!IsTried(segmentIndex, remainingLength));
            _positions[segmentIndex] = int.MaxValue - remainingLength;
        }
    }

    public void Dispose()
    {
        if (_rented is not null)
        {
            ArrayPool<int>.Shared.Return(_rented);
        }
    }
}
