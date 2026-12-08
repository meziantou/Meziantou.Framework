using System.Buffers;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The regions of connected dark pixels of an image (8-connectivity), found from the dark runs of its rows: the runs of
/// adjacent rows that touch, by a side or a corner, are joined with a union-find. The regions are listed in the order of
/// their first pixel, row by row, and each one lists its runs row by row.
/// </summary>
internal sealed class DarkComponents : IDisposable
{
    // The buffers come from the shared pool: one for the runs, one for the regions and one for the order of the runs
    private Run[] _runs;
    private int _runCount;
    private Region[] _regions = [];
    private int[] _runOrder = [];

    private DarkComponents(int capacity)
    {
        _runs = ArrayPool<Run>.Shared.Rent(capacity);
    }

    /// <summary>Gets the number of regions.</summary>
    public int Count { get; private set; }

    public static DarkComponents Create(BinaryImage image, CancellationToken cancellationToken)
    {
        var components = new DarkComponents(Math.Max(16, 16 * image.Height));
        try
        {
            components.Label(image, cancellationToken);
            components.Group();
            return components;
        }
        catch
        {
            components.Dispose();
            throw;
        }
    }

    /// <summary>Gets the number of pixels of a region.</summary>
    public int GetPixelCount(int component) => _regions[component].PixelCount;

    /// <summary>Gets the number of rows of a region: the rows of a connected region are contiguous.</summary>
    public int GetRowCount(int component) => _regions[component].LastRow - _regions[component].FirstRow + 1;

    /// <summary>
    /// Gets the first and the last pixel of each row of a region, written at the index of the row in
    /// <paramref name="minimums"/> and <paramref name="maximums"/>.
    /// </summary>
    /// <returns>The first and the last row of the region: its rows are contiguous.</returns>
    public (int FirstRow, int LastRow) GetRowExtents(int component, int[] minimums, int[] maximums)
    {
        var previousRow = -1;
        var end = _regions[component].RunEnd;
        for (var i = component is 0 ? 0 : _regions[component - 1].RunEnd; i < end; i++)
        {
            ref readonly var run = ref _runs[_runOrder[i]];
            if (run.Row != previousRow)
            {
                minimums[run.Row] = run.Start;
                previousRow = run.Row;
            }

            // The runs of a row come from the left: the last one ends the row
            maximums[run.Row] = run.End - 1;
        }

        return (_regions[component].FirstRow, _regions[component].LastRow);
    }

    public void Dispose()
    {
        if (_runs.Length > 0)
        {
            ArrayPool<Run>.Shared.Return(_runs);
        }

        if (_regions.Length > 0)
        {
            ArrayPool<Region>.Shared.Return(_regions);
        }

        if (_runOrder.Length > 0)
        {
            ArrayPool<int>.Shared.Return(_runOrder);
        }

        (_runs, _regions, _runOrder) = ([], [], []);
    }

    private void Label(BinaryImage image, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<int>.Shared.Rent(image.RunBufferLength);
        try
        {
            var previousFirst = 0;
            var previousEnd = 0;
            for (var y = 0; y < image.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var runs = image.GetRowRuns(y, buffer);
                var first = _runCount;
                var x = 0;
                for (var i = 0; i < runs.Length; i++)
                {
                    // The runs alternate from a light one
                    if ((i & 1) is 1 && runs[i] > 0)
                    {
                        Add(x, x + runs[i], y);
                    }

                    x += runs[i];
                }

                // A run touches the runs of the previous row that start before its end and end after its start, or at a
                // corner: the previous runs that end before it are not compared again for the runs after it
                var candidate = previousFirst;
                for (var run = first; run < _runCount; run++)
                {
                    var (start, end) = (_runs[run].Start, _runs[run].End);
                    while (candidate < previousEnd && _runs[candidate].End < start)
                    {
                        candidate++;
                    }

                    for (var other = candidate; other < previousEnd && _runs[other].Start <= end; other++)
                    {
                        Union(run, other);
                    }
                }

                (previousFirst, previousEnd) = (first, _runCount);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(buffer);
        }
    }

    private void Add(int start, int end, int y)
    {
        if (_runCount == _runs.Length)
        {
            var larger = ArrayPool<Run>.Shared.Rent(_runs.Length * 2);
            _runs.AsSpan(0, _runCount).CopyTo(larger);
            ArrayPool<Run>.Shared.Return(_runs);
            _runs = larger;
        }

        _runs[_runCount] = new Run { Start = start, End = end, Row = y, Parent = _runCount };
        _runCount++;
    }

    private int Find(int run)
    {
        while (_runs[run].Parent != run)
        {
            // Path halving
            _runs[run].Parent = _runs[_runs[run].Parent].Parent;
            run = _runs[run].Parent;
        }

        return run;
    }

    // The root of a set is its first run: a run points to a run before it, or to itself
    private void Union(int a, int b)
    {
        var (rootA, rootB) = (Find(a), Find(b));
        if (rootA != rootB)
        {
            _runs[Math.Max(rootA, rootB)].Parent = Math.Min(rootA, rootB);
        }
    }

    // Numbers the regions in the order of their first run, and lists the runs of each region in their order
    private void Group()
    {
        // A run that is not a root points to a run before it, of the same region, whose region is known: the parent becomes
        // the number of the region
        var count = 0;
        for (var run = 0; run < _runCount; run++)
        {
            var parent = _runs[run].Parent;
            _runs[run].Parent = parent == run ? count++ : _runs[parent].Parent;
        }

        Count = count;
        _regions = ArrayPool<Region>.Shared.Rent(Math.Max(1, count));
        _regions.AsSpan(0, count).Clear();
        for (var run = 0; run < _runCount; run++)
        {
            ref var region = ref _regions[_runs[run].Parent];
            if (region.RunEnd++ is 0)
            {
                region.FirstRow = _runs[run].Row;
            }

            region.LastRow = _runs[run].Row;
            region.PixelCount += _runs[run].End - _runs[run].Start;
        }

        // A counting sort of the runs by region keeps the order of the runs of each region. The ends of the regions are
        // their starts while the runs are placed, then their ends.
        var total = 0;
        for (var i = 0; i < count; i++)
        {
            (_regions[i].RunEnd, total) = (total, total + _regions[i].RunEnd);
        }

        _runOrder = ArrayPool<int>.Shared.Rent(Math.Max(1, _runCount));
        for (var run = 0; run < _runCount; run++)
        {
            _runOrder[_regions[_runs[run].Parent].RunEnd++] = run;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Run
    {
        public int Start;
        public int End;
        public int Row;

        // The parent in the union-find, then the region
        public int Parent;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Region
    {
        public int PixelCount;
        public int FirstRow;
        public int LastRow;

        // The number of runs, then the end of the runs of the region in the order of the runs
        public int RunEnd;
    }
}
