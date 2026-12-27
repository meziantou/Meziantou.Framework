namespace Meziantou.Framework.Pdf.Text;

/// <summary>
/// Values of ranges of codes, a single code being a range of one code. A range added later replaces the earlier ones where
/// they overlap: when the map is built, the codes are split into disjoint segments, each of the last range that contains
/// it, so that a lookup is a binary search. The size of the map depends on the count of ranges, not on their lengths.
/// </summary>
internal sealed class RangeMap<T>
{
    private readonly List<(uint Low, uint High, T Value)> _ranges = [];
    private (uint Low, uint High, int Range)[] _segments = [];

    /// <summary>Gets the ranges, in the order they were added.</summary>
    public IEnumerable<(uint Low, uint High)> Ranges => _ranges.Select(range => (range.Low, range.High));

    public int Count => _ranges.Count;

    public void Add(uint low, uint high, T value) => _ranges.Add((low, high, value));

    /// <summary>Finds the value of the range of a code, and the first code of this range.</summary>
    public bool TryFind(uint code, out T value, out uint low)
    {
        var segments = _segments;
        var lower = 0;
        var upper = segments.Length - 1;
        while (lower <= upper)
        {
            var middle = lower + ((upper - lower) / 2);
            var segment = segments[middle];
            if (code < segment.Low)
            {
                upper = middle - 1;
            }
            else if (code > segment.High)
            {
                lower = middle + 1;
            }
            else
            {
                (low, _, value) = _ranges[segment.Range];
                return true;
            }
        }

        value = default!;
        low = 0;
        return false;
    }

    /// <summary>Splits the ranges into disjoint segments: a sweep over their bounds, with the active ranges in a queue by order.</summary>
    public void Build()
    {
        if (_ranges.Count == 0)
        {
            _segments = [];
            return;
        }

        var events = new (ulong Position, int Range, bool IsStart)[_ranges.Count * 2];
        for (var i = 0; i < _ranges.Count; i++)
        {
            events[2 * i] = (_ranges[i].Low, i, true);
            events[(2 * i) + 1] = ((ulong)_ranges[i].High + 1, i, false);
        }

        Array.Sort(events, (a, b) => a.Position.CompareTo(b.Position));
        var active = new bool[_ranges.Count];
        var queue = new PriorityQueue<int, int>();
        var segments = new List<(uint Low, uint High, int Range)>();
        ulong previous = 0;
        var index = 0;
        while (index < events.Length)
        {
            var position = events[index].Position;
            while (queue.TryPeek(out var ended, out _) && !active[ended])
            {
                queue.Dequeue();
            }

            if (position > previous && queue.TryPeek(out var top, out _))
            {
                var low = (uint)previous;
                var high = (uint)(position - 1);
                if (segments.Count > 0 && segments[^1].Range == top && (ulong)segments[^1].High + 1 == low)
                {
                    segments[^1] = (segments[^1].Low, high, top);
                }
                else
                {
                    segments.Add((low, high, top));
                }
            }

            for (; index < events.Length && events[index].Position == position; index++)
            {
                var range = events[index].Range;
                active[range] = events[index].IsStart;
                if (events[index].IsStart)
                {
                    // The queue gives the smallest priority first: the last range first
                    queue.Enqueue(range, -range);
                }
            }

            previous = position;
        }

        _segments = [.. segments];
    }
}
