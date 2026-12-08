using System.Buffers;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The regions of connected dark pixels of an image (8-connectivity), found from the dark runs of its rows: the runs of
/// adjacent rows that touch, by a side or a corner, are joined with a union-find. The regions are listed in the order of
/// their first pixel, row by row, and each one lists its runs row by row.
/// </summary>
internal sealed class DarkComponents : IDisposable
{
    private int[] _starts;
    private int[] _ends;
    private int[] _rows;
    private int[] _parents;
    private int _runCount;

    private int[] _runOrder = [];
    private int[] _componentStarts = [];
    private int[] _pixelCounts = [];
    private int[] _firstRows = [];
    private int[] _lastRows = [];

    private DarkComponents(int capacity)
    {
        _starts = ArrayPool<int>.Shared.Rent(capacity);
        _ends = ArrayPool<int>.Shared.Rent(capacity);
        _rows = ArrayPool<int>.Shared.Rent(capacity);
        _parents = ArrayPool<int>.Shared.Rent(capacity);
    }

    /// <summary>Gets the number of regions.</summary>
    public int Count { get; private set; }

    public static DarkComponents Create(BinaryImage image, CancellationToken cancellationToken)
    {
        var components = new DarkComponents(Math.Max(16, 4 * image.Height));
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
    public int GetPixelCount(int component) => _pixelCounts[component];

    /// <summary>Gets the number of rows of a region: the rows of a connected region are contiguous.</summary>
    public int GetRowCount(int component) => _lastRows[component] - _firstRows[component] + 1;

    /// <summary>
    /// Gets the first and the last pixel of each row of a region, and its rows: the rows are added to <paramref name="rows"/>
    /// from the first one, and their extents are written at their index in <paramref name="minimums"/> and
    /// <paramref name="maximums"/>.
    /// </summary>
    public void GetRowExtents(int component, List<int> rows, int[] minimums, int[] maximums)
    {
        rows.Clear();
        var previousRow = -1;
        for (var i = _componentStarts[component]; i < _componentStarts[component + 1]; i++)
        {
            var run = _runOrder[i];
            var y = _rows[run];
            if (y != previousRow)
            {
                rows.Add(y);
                minimums[y] = _starts[run];
                previousRow = y;
            }

            // The runs of a row come from the left: the last one ends the row
            maximums[y] = _ends[run] - 1;
        }
    }

    public void Dispose()
    {
        foreach (var array in (ReadOnlySpan<int[]>)[_starts, _ends, _rows, _parents, _runOrder, _componentStarts, _pixelCounts, _firstRows, _lastRows])
        {
            if (array.Length > 0)
            {
                ArrayPool<int>.Shared.Return(array);
            }
        }

        _starts = _ends = _rows = _parents = _runOrder = _componentStarts = _pixelCounts = _firstRows = _lastRows = [];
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
                    var (start, end) = (_starts[run], _ends[run]);
                    while (candidate < previousEnd && _ends[candidate] < start)
                    {
                        candidate++;
                    }

                    for (var other = candidate; other < previousEnd && _starts[other] <= end; other++)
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
        if (_runCount == _starts.Length)
        {
            Grow(ref _starts);
            Grow(ref _ends);
            Grow(ref _rows);
            Grow(ref _parents);
        }

        (_starts[_runCount], _ends[_runCount], _rows[_runCount], _parents[_runCount]) = (start, end, y, _runCount);
        _runCount++;

        void Grow(ref int[] array)
        {
            var larger = ArrayPool<int>.Shared.Rent(array.Length * 2);
            array.AsSpan(0, _runCount).CopyTo(larger);
            ArrayPool<int>.Shared.Return(array);
            array = larger;
        }
    }

    private int Find(int run)
    {
        while (_parents[run] != run)
        {
            // Path halving
            _parents[run] = _parents[_parents[run]];
            run = _parents[run];
        }

        return run;
    }

    private void Union(int a, int b)
    {
        var (rootA, rootB) = (Find(a), Find(b));
        if (rootA != rootB)
        {
            _parents[Math.Max(rootA, rootB)] = Math.Min(rootA, rootB);
        }
    }

    // Numbers the regions in the order of their first run, and lists the runs of each region in their order
    private void Group()
    {
        var runCount = _runCount;
        var componentOfRoot = ArrayPool<int>.Shared.Rent(Math.Max(1, runCount));
        var componentOfRun = ArrayPool<int>.Shared.Rent(Math.Max(1, runCount));
        try
        {
            // The runs are in the order of the pixels: the first run of a region gives it its number
            var count = 0;
            for (var run = 0; run < runCount; run++)
            {
                var root = Find(run);
                if (root == run)
                {
                    componentOfRoot[run] = count++;
                }

                componentOfRun[run] = componentOfRoot[root];
            }

            Count = count;
            _pixelCounts = RentCleared(count);
            _componentStarts = RentCleared(count + 1);
            _firstRows = ArrayPool<int>.Shared.Rent(Math.Max(1, count));
            _lastRows = ArrayPool<int>.Shared.Rent(Math.Max(1, count));
            for (var run = 0; run < runCount; run++)
            {
                var component = componentOfRun[run];
                if (_componentStarts[component + 1]++ is 0)
                {
                    _firstRows[component] = _rows[run];
                }

                _lastRows[component] = _rows[run];
                _pixelCounts[component] += _ends[run] - _starts[run];
            }

            for (var i = 1; i <= count; i++)
            {
                _componentStarts[i] += _componentStarts[i - 1];
            }

            // A counting sort of the runs by region keeps the order of the runs of each region
            _runOrder = ArrayPool<int>.Shared.Rent(Math.Max(1, runCount));
            var next = RentCleared(count);
            try
            {
                for (var run = 0; run < runCount; run++)
                {
                    var component = componentOfRun[run];
                    _runOrder[_componentStarts[component] + next[component]++] = run;
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(next);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(componentOfRoot);
            ArrayPool<int>.Shared.Return(componentOfRun);
        }

        static int[] RentCleared(int length)
        {
            var array = ArrayPool<int>.Shared.Rent(Math.Max(1, length));
            array.AsSpan(0, length).Clear();
            return array;
        }
    }
}
