namespace Meziantou.Framework.Charts;

/// <summary>
/// Groups the x values of the rows into bins and counts them: a histogram when used with a <see cref="RectMark{T}"/>.
/// Each bin becomes a row with <c>X1</c> and <c>X2</c> its edges, <c>Y1</c> zero and <c>Y2</c> its count. The rows are
/// binned separately for each series: the <c>Series</c> channel of the mark, else its <c>Fill</c> or <c>Stroke</c> channel.
/// </summary>
/// <remarks>
/// The edges are round numbers, chosen with the tick algorithm for the number of bins, and the domain is extended to
/// round values. The edges of dates fall on the calendar (days, weeks, months...), and those of durations on round
/// durations. A bin includes its lower edge; the last bin also includes its upper edge.
/// </remarks>
public sealed class BinTransform : Transform
{
    private const int MaxAutomaticCount = 1_000;
    private const int MaxCount = 10_000;
    private const double Day = 86_400_000;
    private double[]? _edges;

    /// <summary>
    /// Gets or sets the rule that chooses the number of bins. The default is <see cref="BinThresholds.Sturges"/>. A rule
    /// chooses about 1,000 bins at most: an outlier would make millions of them with <see cref="BinThresholds.FreedmanDiaconis"/>,
    /// whose bins are as wide as the central values need.
    /// </summary>
    public BinThresholds Thresholds { get; set; }

    /// <summary>Gets or sets the approximate number of bins, or <see langword="null"/> to use <see cref="Thresholds"/>. A number over 10,000 counts as 10,000.</summary>
    public int? Count { get; set; }

    /// <summary>Gets or sets the edges of the bins, in increasing order, or <see langword="null"/> to compute them. Values outside of them are not counted. The unit of the edges of times is the millisecond (since the Unix epoch, for dates).</summary>
    /// <exception cref="ArgumentException">The edges are not finite, or not in increasing order.</exception>
    public IReadOnlyList<double>? Edges
    {
        get => _edges;
        set
        {
            if (value is null)
            {
                _edges = null;
                return;
            }

            double[] edges = [.. value];
            for (var i = 0; i < edges.Length; i++)
            {
                if (!double.IsFinite(edges[i]))
                    throw new ArgumentException("The edges of the bins must be finite numbers.", nameof(value));

                if (i > 0 && edges[i] <= edges[i - 1])
                    throw new ArgumentException("The edges of the bins must be in increasing order.", nameof(value));
            }

            _edges = edges;
        }
    }

    internal override MarkData Apply(MarkData data)
    {
        var x = data.X ?? data.X1;
        if (x is not { IsContinuous: true })
            return data;

        var edges = _edges is { Length: >= 2 } explicitEdges ? explicitEdges : ComputeEdges(x.Numbers, x.Kind);
        var groups = data.GroupBySeries();
        var binCount = Math.Max(0, edges.Length - 1);
        var x1 = new List<double>();
        var x2 = new List<double>();
        var counts = new List<double>();
        var firstRows = new List<int>();
        var titles = new List<string?>();
        var edgeTexts = edges.Select(edge => ValueFormats.Format(edge, x.Kind)).ToArray();
        foreach (var group in groups)
        {
            var histogram = new double[binCount];
            foreach (var row in group)
            {
                var index = FindBin(edges, x.Numbers[row]);
                if (index >= 0)
                {
                    histogram[index]++;
                }
            }

            for (var i = 0; i < binCount; i++)
            {
                x1.Add(edges[i]);
                x2.Add(edges[i + 1]);
                counts.Add(histogram[i]);
                firstRows.Add(group.Count > 0 ? group[0] : -1);
                titles.Add("[" + edgeTexts[i] + ", " + edgeTexts[i + 1] + (i == binCount - 1 ? "]" : ")") + ": ");
            }
        }

        // Without rows, there is a single group, which is empty: its bins have no series
        var result = new MarkData(counts.Count)
        {
            X1 = ChannelValues.FromNumbers([.. x1], x.Kind),
            X2 = ChannelValues.FromNumbers([.. x2], x.Kind),
            Y1 = ChannelValues.FromNumbers(new double[counts.Count]),
            Y2 = ChannelValues.FromNumbers([.. counts]),
            Fill = SelectSeries(data.Fill),
            Stroke = SelectSeries(data.Stroke),
            Series = SelectSeries(data.Series),
            Group = SelectSeries(data.Group),
            TitlePrefixes = [.. titles],
        };
        result.UpdateTitles(result.Y2);
        return result;

        // The color of a series is a name: a histogram has a single color, even when the channel has numbers
        ChannelValues? SelectSeries(ChannelValues? channel)
            => channel is null ? null : ChannelValues.FromCategories([.. firstRows.Select(row => row < 0 ? null : channel.GetCategory(row))]);
    }

    /// <summary>Returns the index of the bin of a value, or -1 when it is outside of the edges.</summary>
    internal static int FindBin(double[] edges, double value)
    {
        if (double.IsNaN(value) || edges.Length < 2 || value < edges[0] || value > edges[^1])
            return -1;

        var index = Array.BinarySearch(edges, value);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return Math.Min(index, edges.Length - 2);
    }

    internal double[] ComputeEdges(double[] values, ChannelKind kind = ChannelKind.Number)
    {
        var sorted = BoxStatistics.ToSortedArray(values.Where(value => !double.IsNaN(value)));
        if (sorted.Length is 0)
            return [0, 1];

        var min = sorted[0];
        var max = sorted[^1];
        if (min == max)
        {
            // The day of a single date
            if (kind is ChannelKind.Time && TimeFormats.IsInRange(min))
                return [Math.Floor(min / Day) * Day, (Math.Floor(min / Day) + 1) * Day];

            return [GetDistinctEdge(min, -0.5), GetDistinctEdge(min, 0.5)];
        }

        var count = Count is { } explicitCount ? Math.Min(explicitCount, MaxCount) : Thresholds switch
        {
            BinThresholds.Scott => GetCount(min, max, 3.49 * StandardDeviation(sorted) * Math.Pow(sorted.Length, -1.0 / 3)),
            BinThresholds.FreedmanDiaconis => GetCount(min, max, 2 * (BoxStatistics.Quantile(sorted, 0.75) - BoxStatistics.Quantile(sorted, 0.25)) * Math.Pow(sorted.Length, -1.0 / 3)),
            _ => (int)Math.Ceiling(Math.Log2(sorted.Length)) + 1,
        };

        count = Math.Max(1, count);
        if (kind is ChannelKind.Time && GetTimeEdges(min, max, count) is { } timeEdges)
            return timeEdges;

        if (kind is ChannelKind.Duration or ChannelKind.TimeOfDay && double.IsFinite(min) && double.IsFinite(max))
        {
            var (first, last) = TickGenerator.NiceDuration(min, max, count);
            var durationEdges = TickGenerator.DurationTicks(first, last, count);
            if (durationEdges.Length >= 2 && durationEdges[0] <= min && durationEdges[^1] >= max)
                return durationEdges;
        }

        var (start, stop) = TickGenerator.Nice(min, max, count);

        // The ticks between large values can be closer than what a double can represent
        double[] edges = [.. TickGenerator.Ticks(start, stop, count).Distinct()];
        return edges.Length >= 2 ? edges : [start, stop];

        static int GetCount(double min, double max, double width) => width > 0 ? (int)Math.Min(MaxAutomaticCount, Math.Ceiling((max - min) / width)) : 1;
    }

    /// <summary>Returns the dates of the calendar around the values, or <see langword="null"/> when they are out of the range of <see cref="DateTime"/>.</summary>
    private static double[]? GetTimeEdges(double min, double max, int count)
    {
        if (!TimeFormats.IsInRange(min) || !TimeFormats.IsInRange(max))
            return null;

        var interval = TimeInterval.Choose(min, max, count);
        double[] edges;
        if (interval.Unit is TimeUnit.Day && interval.Step > 1)
        {
            // The ticks of every other day restart each month, which would make bins of a single day
            var width = interval.Step * Day;
            var first = Math.Floor(min / width);
            edges = [.. Enumerable.Range(0, (int)(Math.Ceiling(max / width) - first) + 1).Select(i => (first + i) * width)];
        }
        else
        {
            edges = [.. interval.Range(interval.Floor(min), interval.Ceiling(max)).Distinct()];
        }

        return edges.Length >= 2 && edges[0] <= min && edges[^1] >= max ? edges : null;
    }

    /// <summary>Returns the value moved by the offset, or the next finite value in its direction when the offset is lost to rounding.</summary>
    private static double GetDistinctEdge(double value, double offset)
    {
        var edge = value + offset;
        if (edge != value || !double.IsFinite(value))
            return edge;

        var next = offset < 0 ? double.BitDecrement(value) : double.BitIncrement(value);
        return double.IsFinite(next) ? next : value;
    }

    private static double StandardDeviation(double[] values)
    {
        if (values.Length < 2)
            return 0;

        var mean = values.Average();
        var sum = values.Sum(value => (value - mean) * (value - mean));
        return Math.Sqrt(sum / (values.Length - 1));
    }
}
