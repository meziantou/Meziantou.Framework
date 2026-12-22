namespace Meziantou.Framework.Charts;

/// <summary>
/// Replaces the y value of each row with a reduction (a mean, by default) of the y values of the rows around it, in the
/// order of the rows, for each series: a moving average. At the ends of a series, the window has fewer rows.
/// </summary>
public sealed class WindowTransform : Transform
{
    private int _size = 3;

    /// <summary>Gets or sets the number of rows of the window. The default is 3.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int Size
    {
        get => _size;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _size = value;
        }
    }

    /// <summary>Gets or sets how the y values of the window are combined. The default is <see cref="GroupReducer.Mean"/>.</summary>
    public GroupReducer Reducer { get; set; } = GroupReducer.Mean;

    /// <summary>Gets or sets where the window is, relative to its row. The default is <see cref="WindowAnchor.Middle"/>.</summary>
    public WindowAnchor Anchor { get; set; }

    internal override MarkData Apply(MarkData data)
    {
        if (data.GetAmounts() is not { } amounts)
            return data;

        var reduced = new double[data.Count];
        foreach (var series in data.GroupBySeries())
        {
            var values = new double[series.Count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = amounts.Numbers[series[i]];
            }

            var results = Reduce(values);
            for (var i = 0; i < results.Length; i++)
            {
                reduced[series[i]] = results[i];
            }
        }

        var result = data.Select([.. Enumerable.Range(0, data.Count)]);
        var channel = ChannelValues.FromNumbers(reduced, GroupTransform.GetKind(Reducer, amounts));
        result.UpdateTitles(channel);
        if (data.Y is null && data.Y1 is not null)
        {
            // An interval, such as a bar of a histogram, keeps its start
            for (var i = 0; i < reduced.Length; i++)
            {
                reduced[i] += data.Y1.Numbers[i];
            }

            result.Y2 = channel;
        }
        else if (data.Y is null)
        {
            result.Y2 = channel;
        }
        else
        {
            result.Y = channel;
        }

        return result;
    }

    private double[] Reduce(double[] values)
    {
        var (before, after) = Anchor switch
        {
            WindowAnchor.End => (Size - 1, 0),
            WindowAnchor.Start => (0, Size - 1),
            _ => ((Size - 1) / 2, Size / 2),
        };

        var results = new double[values.Length];
        switch (Reducer)
        {
            case GroupReducer.Count:
                for (var i = 0; i < results.Length; i++)
                {
                    var (start, end) = GetWindow(i);
                    results[i] = end - start + 1;
                }

                break;

            case GroupReducer.Median:
                ReduceMedian();
                break;

            case GroupReducer.Min:
                ReduceBlocks(Math.Min, double.PositiveInfinity, (value, _) => value);
                break;

            case GroupReducer.Max:
                ReduceBlocks(Math.Max, double.NegativeInfinity, (value, _) => value);
                break;

            case GroupReducer.Mean:
                ReduceBlocks((left, right) => left + right, 0, (value, count) => value / count);
                break;

            default:
                ReduceBlocks((left, right) => left + right, 0, (value, _) => value);
                break;
        }

        return results;

        (int Start, int End) GetWindow(int index) => (Math.Max(0, index - before), index + Math.Min(after, values.Length - 1 - index));

        // The values are divided into blocks as long as the window, so a window is the end of a block and the start of the
        // next one, whose reductions are computed once for all the windows. Unlike a running total, no value is ever
        // subtracted: the rounding errors do not accumulate, and an infinite value does not outlive its window.
        void ReduceBlocks(Func<double, double, double> combine, double identity, Func<double, int, double> finish)
        {
            var size = Math.Min(Size, Math.Max(1, values.Length));
            var starts = new double[values.Length];
            var ends = new double[values.Length];
            var counts = new int[values.Length + 1];
            for (var i = 0; i < values.Length; i++)
            {
                var value = double.IsNaN(values[i]) ? identity : values[i];
                starts[i] = i % size is 0 ? value : combine(starts[i - 1], value);
                counts[i + 1] = counts[i] + (double.IsNaN(values[i]) ? 0 : 1);
            }

            for (var i = values.Length - 1; i >= 0; i--)
            {
                var value = double.IsNaN(values[i]) ? identity : values[i];
                ends[i] = i == values.Length - 1 || (i + 1) % size is 0 ? value : combine(value, ends[i + 1]);
            }

            for (var i = 0; i < results.Length; i++)
            {
                var (start, end) = GetWindow(i);
                var count = counts[end + 1] - counts[start];
                if (count is 0)
                {
                    results[i] = GroupTransform.Reduce(Reducer, end - start + 1, []);
                    continue;
                }

                // At the ends of the series, the window is shorter than a block and can be inside a single one, which it
                // then starts or ends
                var reduction = start / size != end / size ? combine(ends[start], starts[end]) : start % size is 0 ? starts[end] : ends[start];
                results[i] = finish(reduction, count);
            }
        }

        // The values of the window stay sorted: the value that enters it is inserted, the value that leaves it is removed
        void ReduceMedian()
        {
            var sorted = new List<double>(Math.Min(Size, values.Length));
            var first = 0;
            var last = -1;
            for (var i = 0; i < results.Length; i++)
            {
                var (start, end) = GetWindow(i);
                for (; last < end; last++)
                {
                    var value = values[last + 1];
                    if (!double.IsNaN(value))
                    {
                        var index = sorted.BinarySearch(value);
                        sorted.Insert(index < 0 ? ~index : index, value);
                    }
                }

                for (; first < start; first++)
                {
                    if (!double.IsNaN(values[first]))
                    {
                        sorted.RemoveAt(sorted.BinarySearch(values[first]));
                    }
                }

                results[i] = BoxStatistics.Quantile(sorted, 0.5);
            }
        }
    }
}
