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
    // The buffers come from the shared pool: the runs, the index of the first run of each row, and the regions. A run takes
    // 12 bytes: at most 6 bytes a pixel, for one dark pixel out of two.
    private Run[] _runs;
    private int _runCount;
    private int[] _rowStarts;
    private Region[] _regions = [];

    private DarkComponents(int capacity, int height)
    {
        _runs = ArrayPool<Run>.Shared.Rent(capacity);
        _rowStarts = ArrayPool<int>.Shared.Rent(height + 1);
    }

    /// <summary>Gets the number of regions.</summary>
    public int Count { get; private set; }

    public static DarkComponents Create(BinaryImage image, CancellationToken cancellationToken)
    {
        var components = new DarkComponents(Math.Max(16, 16 * image.Height), image.Height);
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
        ref readonly var region = ref _regions[component];
        var row = region.FirstRow;
        var previousRow = -1;
        for (var run = region.FirstRun; run >= 0; run = _runs[run].Next)
        {
            // The runs of a region come in their order: the row of a run is the last row that starts before it
            while (run >= _rowStarts[row + 1])
            {
                row++;
            }

            if (row != previousRow)
            {
                minimums[row] = _runs[run].Start;
                previousRow = row;
            }

            // The runs of a row come from the left: the last one ends the row
            maximums[row] = _runs[run].End - 1;
        }

        return (region.FirstRow, region.LastRow);
    }

    public void Dispose()
    {
        if (_runs.Length > 0)
        {
            ArrayPool<Run>.Shared.Return(_runs);
        }

        if (_rowStarts.Length > 0)
        {
            ArrayPool<int>.Shared.Return(_rowStarts);
        }

        if (_regions.Length > 0)
        {
            ArrayPool<Region>.Shared.Return(_regions);
        }

        (_runs, _rowStarts, _regions) = ([], [], []);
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
                _rowStarts[y] = first;
                var x = 0;
                for (var i = 0; i < runs.Length; i++)
                {
                    // The runs alternate from a light one
                    if ((i & 1) is 1 && runs[i] > 0)
                    {
                        Add(x, x + runs[i]);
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

            _rowStarts[image.Height] = _runCount;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(buffer);
        }
    }

    private void Add(int start, int end)
    {
        if (_runCount == _runs.Length)
        {
            var larger = ArrayPool<Run>.Shared.Rent(_runs.Length * 2);
            _runs.AsSpan(0, _runCount).CopyTo(larger);
            ArrayPool<Run>.Shared.Return(_runs);
            _runs = larger;
        }

        _runs[_runCount] = new Run { Start = start, End = end, Next = _runCount };
        _runCount++;
    }

    // While the runs are labeled, Next is the parent of the run in the union-find
    private int Find(int run)
    {
        while (_runs[run].Next != run)
        {
            // Path halving
            _runs[run].Next = _runs[_runs[run].Next].Next;
            run = _runs[run].Next;
        }

        return run;
    }

    // The root of a set is its first run: a run points to a run before it, or to itself
    private void Union(int a, int b)
    {
        var (rootA, rootB) = (Find(a), Find(b));
        if (rootA != rootB)
        {
            _runs[Math.Max(rootA, rootB)].Next = Math.Min(rootA, rootB);
        }
    }

    // Numbers the regions in the order of their first run, and links the runs of each region in their order
    private void Group()
    {
        // A run that is not a root points to a run before it, of the same region, whose region is known: the parent becomes
        // the number of the region
        var count = 0;
        for (var run = 0; run < _runCount; run++)
        {
            var parent = _runs[run].Next;
            _runs[run].Next = parent == run ? count++ : _runs[parent].Next;
        }

        Count = count;
        _regions = ArrayPool<Region>.Shared.Rent(Math.Max(1, count));
        _regions.AsSpan(0, count).Clear();
        var row = 0;
        for (var run = 0; run < _runCount; run++)
        {
            while (run >= _rowStarts[row + 1])
            {
                row++;
            }

            ref var region = ref _regions[_runs[run].Next];
            if (region.PixelCount is 0)
            {
                region.FirstRow = row;
            }

            region.LastRow = row;
            region.PixelCount += _runs[run].End - _runs[run].Start;
        }

        // The runs of each region are linked from the last one backward: the region becomes the next run of the region
        for (var i = 0; i < count; i++)
        {
            _regions[i].FirstRun = -1;
        }

        for (var run = _runCount - 1; run >= 0; run--)
        {
            ref var region = ref _regions[_runs[run].Next];
            (_runs[run].Next, region.FirstRun) = (region.FirstRun, run);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Run
    {
        public int Start;
        public int End;

        // The parent in the union-find, then the region, then the next run of the region or -1
        public int Next;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Region
    {
        public int PixelCount;
        public int FirstRow;
        public int LastRow;
        public int FirstRun;
    }
}
