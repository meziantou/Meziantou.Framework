using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Layout;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The region painted in a container root (https://w3c.github.io/container-timing/): a union of rectangles, its area (the
/// overlapping parts are counted once) and its bounding rectangle.
/// </summary>
/// <remarks>
/// The region is a list of horizontal bands sorted from the top, which do not overlap, and each band is a list of disjoint
/// intervals sorted from the left. The adjacent bands that have the same intervals are merged, so the size of the region depends
/// on its shape, not on the number of rectangles it was built from. A rectangle only changes the bands it intersects.
/// </remarks>
internal sealed class ContainerTimingRegion
{
    private const double MinNewArea = 1e-6;

    private readonly List<Band> _bands = [];

    /// <summary>Gets the area of the region.</summary>
    public double Area { get; private set; }

    /// <summary>Gets the bounding rectangle of the rectangles of the region.</summary>
    public PhysicalRect Bounds { get; private set; }

    /// <summary>Gets the number of bands of the region.</summary>
    public int BandCount => _bands.Count;

    /// <summary>Adds a rectangle to the region, and returns whether the region grew (the rectangle is not covered by the region).</summary>
    public bool Add(PhysicalRect rect)
    {
        if (!(rect.Right > rect.Left) || !(rect.Bottom > rect.Top))
            return false;

        var newArea = (rect.Width * rect.Height) - GetCoveredArea(rect);
        if (!(newArea > MinNewArea))
            return false;

        Insert(rect.Left, rect.Top, rect.Right, rect.Bottom);
        Area += newArea;
        Bounds = Bounds.Union(rect);
        return true;
    }

    /// <summary>The area of the part of a rectangle that is in the region.</summary>
    private double GetCoveredArea(PhysicalRect rect)
    {
        var area = 0d;
        for (var i = FindBand(rect.Top); i < _bands.Count && _bands[i].Top < rect.Bottom; i++)
        {
            var band = _bands[i];
            var width = 0d;
            for (var j = FindInterval(band.Intervals, rect.Left); j < band.Intervals.Count && band.Intervals[j].Start < rect.Right; j++)
            {
                width += Math.Min(band.Intervals[j].End, rect.Right) - Math.Max(band.Intervals[j].Start, rect.Left);
            }

            area += width * (Math.Min(band.Bottom, rect.Bottom) - Math.Max(band.Top, rect.Top));
        }

        return area;
    }

    private void Insert(double left, double top, double right, double bottom)
    {
        var first = FindBand(top);
        var replaced = new List<Band>();
        var position = top;
        var index = first;
        for (; index < _bands.Count && _bands[index].Top < bottom; index++)
        {
            var band = _bands[index];
            if (band.Top < top)
            {
                // The part of the band above the rectangle
                Append(replaced, new Band(band.Top, top, band.Intervals));
            }
            else if (position < band.Top)
            {
                // The gap between two bands
                Append(replaced, new Band(position, band.Top, [new Interval(left, right)]));
            }

            var end = Math.Min(band.Bottom, bottom);
            Append(replaced, new Band(Math.Max(band.Top, top), end, AddInterval(band.Intervals, left, right)));
            if (band.Bottom > bottom)
            {
                // The part of the band below the rectangle
                Append(replaced, new Band(bottom, band.Bottom, band.Intervals));
            }

            position = end;
        }

        if (position < bottom)
        {
            Append(replaced, new Band(position, bottom, [new Interval(left, right)]));
        }

        // The bands around the changed bands can have the same intervals
        if (first > 0)
        {
            var previous = _bands[first - 1];
            var start = replaced[0];
            if (CanMerge(previous, start))
            {
                first--;
                replaced[0] = new Band(previous.Top, start.Bottom, previous.Intervals);
            }
        }

        if (index < _bands.Count)
        {
            Append(replaced, _bands[index]);
            index++;
        }

        _bands.RemoveRange(first, index - first);
        _bands.InsertRange(first, replaced);
    }

    private static void Append(List<Band> bands, Band band)
    {
        if (bands.Count > 0 && CanMerge(bands[^1], band))
        {
            bands[^1] = new Band(bands[^1].Top, band.Bottom, band.Intervals);
        }
        else
        {
            bands.Add(band);
        }
    }

    private static bool CanMerge(Band above, Band below)
        => above.Bottom == below.Top && CollectionsMarshal.AsSpan(above.Intervals).SequenceEqual(CollectionsMarshal.AsSpan(below.Intervals));

    /// <summary>Returns the intervals of a band with another interval (the lists are immutable: the bands share them).</summary>
    private static List<Interval> AddInterval(List<Interval> intervals, double start, double end)
    {
        // The intervals that touch the new one are merged with it
        var first = FindInterval(intervals, start);
        if (first > 0 && intervals[first - 1].End == start)
        {
            first--;
        }

        var last = first;
        while (last < intervals.Count && intervals[last].Start <= end)
        {
            start = Math.Min(start, intervals[last].Start);
            end = Math.Max(end, intervals[last].End);
            last++;
        }

        if (last - first == 1 && intervals[first].Start == start && intervals[first].End == end)
            return intervals;

        var result = new List<Interval>(intervals.Count - (last - first) + 1);
        result.AddRange(CollectionsMarshal.AsSpan(intervals)[..first]);
        result.Add(new Interval(start, end));
        result.AddRange(CollectionsMarshal.AsSpan(intervals)[last..]);
        return result;
    }

    /// <summary>The index of the first band that ends below a position.</summary>
    private int FindBand(double top)
    {
        var low = 0;
        var high = _bands.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_bands[middle].Bottom <= top)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>The index of the first interval that ends after a position.</summary>
    private static int FindInterval(List<Interval> intervals, double start)
    {
        var low = 0;
        var high = intervals.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (intervals[middle].End <= start)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Interval(double Start, double End);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Band(double Top, double Bottom, List<Interval> Intervals);
}
