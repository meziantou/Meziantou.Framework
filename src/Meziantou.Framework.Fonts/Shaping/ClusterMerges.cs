namespace Meziantou.Framework.Fonts;

/// <summary>
/// The merges of clusters of glyphs that move one at a time inside the range each merge takes: what
/// <see cref="GlyphBuffer.MergeClusters"/> gives for each merge in its turn, in a time linear in the glyphs merged.
/// </summary>
/// <remarks>
/// <para>
/// A glyph that moves inside the range just merged does not change the cluster at each index: the merges give the
/// clusters by index whatever the moves, so they are applied to the clusters by index, and the moves to the glyphs. The
/// glyphs merged are kept as regions that have one cluster each, sorted by index (a stack: the merges end at indexes
/// that do not decrease), and the clusters are written once all the merges are known
/// (<see cref="Apply(Span{GlyphInfo})"/>), after the glyphs moved.
/// </para>
/// <para>
/// Each merge reads the clusters of its range, then the glyphs its extension takes, which join its region: a glyph is
/// read once before it joins a region, and a region is read once before it joins another one.
/// </para>
/// </remarks>
internal ref struct ClusterMerges
{
    private readonly ReadOnlySpan<GlyphInfo> _info;
    private readonly Span<int> _starts;
    private readonly Span<int> _ends;
    private readonly Span<int> _clusters;
    private int _count;

    /// <summary>Starts the merges of the clusters of glyphs.</summary>
    /// <param name="info">The glyphs, with their clusters before the merges.</param>
    /// <param name="regions">Three integers for each merge.</param>
    public ClusterMerges(ReadOnlySpan<GlyphInfo> info, Span<int> regions)
    {
        _info = info;
        var capacity = regions.Length / 3;
        _starts = regions[..capacity];
        _ends = regions.Slice(capacity, capacity);
        _clusters = regions.Slice(2 * capacity, capacity);
    }

    /// <summary>Merges the clusters of a range, as <see cref="GlyphBuffer.MergeClusters"/> does.</summary>
    /// <param name="start">The start of the range.</param>
    /// <param name="end">The end of the range, not before the end of the previous merge.</param>
    public void Merge(int start, int end)
    {
        if (end - start < 2)
            return;

        var smallest = int.MaxValue;
        var largest = int.MinValue;

        // The regions in the range, from the last one, and the glyphs between them, which have their own clusters. The
        // range starts before the regions that start before it, as their glyphs have the cluster of its start; it ends
        // after the region that ends after it, as their glyphs have the cluster of its end.
        var scanned = end;
        var mergeStart = start;
        var startCluster = _info[start].Cluster;
        var mergeEnd = end;
        var endCluster = _info[end - 1].Cluster;
        var isFirst = true;
        while (_count > 0 && _ends[_count - 1] > start)
        {
            _count--;
            var regionStart = _starts[_count];
            var regionEnd = _ends[_count];
            var cluster = _clusters[_count];
            if (isFirst && regionEnd >= end)
            {
                mergeEnd = regionEnd;
                endCluster = cluster;
            }

            isFirst = false;
            Include(_info[Math.Min(regionEnd, scanned)..scanned], ref smallest, ref largest);
            smallest = Math.Min(smallest, cluster);
            largest = Math.Max(largest, cluster);
            if (regionStart <= start)
            {
                mergeStart = regionStart;
                startCluster = cluster;
            }

            scanned = Math.Max(regionStart, start);
        }

        Include(_info[start..scanned], ref smallest, ref largest);

        // A range of one cluster is one already (GlyphBuffer.MergeClusters): it is not extended, as the glyphs around it
        // that share its cluster would be walked over at each merge. It is a region, which the next merges do not read again.
        if (smallest == largest)
        {
            Add(mergeStart, mergeEnd, smallest);
            return;
        }

        // The glyphs after the range that share the cluster of the glyph before them, or have the largest one.
        var previous = endCluster;
        while (mergeEnd < _info.Length && (_info[mergeEnd].Cluster == previous || _info[mergeEnd].Cluster == largest))
        {
            previous = _info[mergeEnd].Cluster;
            mergeEnd++;
        }

        // The glyphs and the regions before the range that share the cluster of what follows them, or have the largest
        // one, up to one that has the cluster of the merge already: the glyph before the range does when the range starts
        // inside a region that has it.
        var next = startCluster;
        while (mergeStart > 0 && (mergeStart == start || next != smallest))
        {
            var isRegion = _count > 0 && _ends[_count - 1] == mergeStart;
            var cluster = isRegion ? _clusters[_count - 1] : _info[mergeStart - 1].Cluster;
            if (cluster == smallest || (cluster != next && cluster != largest))
                break;

            if (isRegion)
            {
                _count--;
                mergeStart = _starts[_count];
            }
            else
            {
                mergeStart--;
            }

            next = cluster;
        }

        Add(mergeStart, mergeEnd, smallest);
    }

    private void Add(int start, int end, int cluster)
    {
        _starts[_count] = start;
        _ends[_count] = end;
        _clusters[_count] = cluster;
        _count++;
    }

    /// <summary>Writes the clusters of the regions merged.</summary>
    /// <param name="info">The glyphs, once they moved.</param>
    public readonly void Apply(Span<GlyphInfo> info)
    {
        for (var i = 0; i < _count; i++)
        {
            foreach (ref var glyph in info[_starts[i].._ends[i]])
            {
                glyph.Cluster = _clusters[i];
            }
        }
    }

    private static void Include(ReadOnlySpan<GlyphInfo> glyphs, ref int smallest, ref int largest)
    {
        foreach (ref readonly var glyph in glyphs)
        {
            smallest = Math.Min(smallest, glyph.Cluster);
            largest = Math.Max(largest, glyph.Cluster);
        }
    }
}
