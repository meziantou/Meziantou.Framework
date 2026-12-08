namespace Meziantou.Framework.Barcodes.Internal.Linear;

/// <summary>
/// The runs of a scan line across linear barcodes: alternating light and dark widths, the first one light (possibly 0
/// wide), in any unit. A line can be set again with other runs: the decoder reuses its buffers from one line to the next.
/// </summary>
internal sealed class ScanLine
{
    private double[] _runs = [];
    private double[] _positions = [0];
    private int _count;

    public ScanLine()
    {
    }

    public ScanLine(ReadOnlySpan<int> runs)
    {
        Set(runs);
    }

    public ReadOnlySpan<double> Runs => _runs.AsSpan(0, _count);

    public int Count => _count;

    public double TotalWidth => _positions[_count];

    /// <summary>Gets the position of the start of a run, or of the end of the line for <see cref="Count"/>.</summary>
    public double GetPosition(int run) => _positions.AsSpan(0, _count + 1)[run];

    public double GetWidth(int start, int count)
    {
        var positions = _positions.AsSpan(0, _count + 1);
        return positions[start + count] - positions[start];
    }

    /// <summary>Gets whether the run is dark: the runs at odd indices.</summary>
    public static bool IsDark(int run) => (run & 1) is 1;

    /// <summary>Sets the runs of the line.</summary>
    public void Set(ReadOnlySpan<int> runs)
    {
        var target = Prepare(runs.Length);
        for (var i = 0; i < runs.Length; i++)
        {
            target[i] = runs[i];
        }

        UpdatePositions();
    }

    /// <summary>
    /// Sets the runs of the line to those of <paramref name="source"/> with the bars <paramref name="growth"/> narrower on
    /// each side and the spaces as much wider: the correction of the ink spread of a printed symbol, or of a threshold
    /// that is not in the middle of the gray levels.
    /// </summary>
    public void SetCompensated(ScanLine source, double growth)
    {
        var runs = source.Runs;
        var target = Prepare(runs.Length);
        for (var i = 0; i < runs.Length; i++)
        {
            target[i] = Math.Max(0.01, runs[i] + (IsDark(i) ? -2 * growth : 2 * growth));
        }

        UpdatePositions();
    }

    /// <summary>Sets the runs of the line to those of <paramref name="source"/> read from the other end, starting with a light run.</summary>
    public void SetReversed(ScanLine source)
    {
        var runs = source.Runs;
        var padding = IsDark(runs.Length - 1) ? 1 : 0;
        var target = Prepare(runs.Length + padding);
        if (padding is 1)
        {
            target[0] = 0;
        }

        for (var i = 0; i < runs.Length; i++)
        {
            target[padding + i] = runs[runs.Length - 1 - i];
        }

        UpdatePositions();
    }

    private Span<double> Prepare(int count)
    {
        if (_runs.Length < count)
        {
            // The lines of an image have different numbers of runs: doubling the buffers reallocates them a few times only
            var length = Math.Max(count, _runs.Length * 2);
            _runs = new double[length];
            _positions = new double[length + 1];
        }

        _count = count;
        return _runs.AsSpan(0, count);
    }

    private void UpdatePositions()
    {
        var runs = Runs;
        var positions = _positions.AsSpan(0, runs.Length + 1);
        positions[0] = 0;
        for (var i = 0; i < runs.Length; i++)
        {
            positions[i + 1] = positions[i] + Math.Max(0, runs[i]);
        }
    }
}
