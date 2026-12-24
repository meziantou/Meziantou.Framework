using System.Runtime.InteropServices;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>
/// The union of intervals: sorted intervals that neither overlap nor touch, and the count of the gaps between them that are
/// wide enough. An interval that is added changes only its neighbors, however many the others are.
/// </summary>
/// <param name="gap">The narrowest gap that counts.</param>
internal sealed class IntervalSet(double gap)
{
    private readonly SortedSet<Interval> _intervals = new(Comparer<Interval>.Create((x, y) => x.Start.CompareTo(y.Start)));
    private int _gapCount;

    /// <summary>Gets a value indicating whether a gap between two intervals is wide enough.</summary>
    public bool HasGap => _gapCount > 0;

    /// <summary>Adds an interval.</summary>
    public void Add(double start, double end)
    {
        var previous = GetLast(start);
        if (previous is { } overlapped && overlapped.End >= start)
        {
            if (overlapped.End >= end)
                return;

            start = overlapped.Start;
        }

        // The intervals that the new one covers or touches are merged into it, with the gaps around them
        var next = GetFirst(start);
        while (next is { } covered && covered.Start <= end)
        {
            _intervals.Remove(covered);
            previous = GetLast(start);
            next = GetFirst(start);
            CountGap(previous, covered, -1);
            CountGap(covered, next, -1);
            CountGap(previous, next, 1);
            end = Math.Max(end, covered.End);
        }

        var added = new Interval(start, end);
        CountGap(previous, next, -1);
        CountGap(previous, added, 1);
        CountGap(added, next, 1);
        _intervals.Add(added);
    }

    private void CountGap(Interval? left, Interval? right, int change)
    {
        if (left is { } first && right is { } second && second.Start - first.End >= gap)
        {
            _gapCount += change;
        }
    }

    /// <summary>Gets the last interval that starts at a position or before it.</summary>
    private Interval? GetLast(double position)
    {
        if (_intervals.Count == 0 || _intervals.Min is var first && first.Start.CompareTo(position) > 0)
            return null;

        return _intervals.GetViewBetween(first, new Interval(position, position)).Max;
    }

    /// <summary>Gets the first interval that starts at a position or after it.</summary>
    private Interval? GetFirst(double position)
    {
        if (_intervals.Count == 0 || _intervals.Max is var last && last.Start.CompareTo(position) < 0)
            return null;

        return _intervals.GetViewBetween(new Interval(position, position), last).Min;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Interval(double Start, double End);
}
