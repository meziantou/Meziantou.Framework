namespace Meziantou.Framework.Charts;

/// <summary>
/// Stacks the y values of the rows that share an x value (or an <c>X1</c> value, for rectangles), one series above the other. The series of a row is given by
/// the <c>Series</c> channel of the mark, else its <c>Fill</c> or <c>Stroke</c> channel. Bars become stacked bars and
/// areas become stacked areas. With <see cref="BarMark{T}.Group"/>, each group has its own stack.
/// </summary>
/// <remarks>
/// An area that has no row for an x value of another series, between two of its own rows, gets a point there, so the areas
/// never overlap: the value of the step for the curves made of steps, else a linear interpolation between these two rows.
/// A plot whose areas get more than 1,000,000 of these points is not drawn: an <see cref="InvalidOperationException"/> is thrown.
/// </remarks>
public sealed class StackTransform : Transform
{
    /// <summary>The largest number of points added to the areas of a mark: the rows of many series that are far apart would get millions of them.</summary>
    internal const int MaxMissingPoints = 1_000_000;

    /// <summary>Gets or sets where the stacks start. The default is <see cref="StackOffset.Diverging"/>.</summary>
    public StackOffset Offset { get; set; } = StackOffset.Diverging;

    /// <summary>Gets or sets the order of the series. The default is <see cref="StackOrder.Given"/>.</summary>
    public StackOrder Order { get; set; }

    internal override bool IsStack => true;

    internal override MarkData Apply(MarkData data)
    {
        if (data.GetAmounts() is not { } y || (data.X ?? data.X1) is null)
            return data;

        if (data is { IsArea: true, X: { } areaX })
        {
            (data, y) = AddMissingPoints(data, areaX, y);
        }

        var x = (data.X ?? data.X1)!;
        var seriesKey = data.SeriesKey;
        var series = MarkData.GroupBy(data.Count, seriesKey);
        var values = y.Numbers;
        var seriesOrder = GetSeriesOrder(series, values, x);
        var rank = new int[data.Count];
        for (var s = 0; s < seriesOrder.Count; s++)
        {
            foreach (var row in series[seriesOrder[s]])
            {
                rank[row] = s;
            }
        }

        var y1 = new double[data.Count];
        var y2 = new double[data.Count];
        foreach (var stack in GroupByX(x, data.Count, data.Group))
        {
            stack.Sort((a, b) => rank[a].CompareTo(rank[b]) is var result and not 0 ? result : a.CompareTo(b));
            double positive = 0;
            double negative = 0;
            double total = 0;
            foreach (var row in stack)
            {
                var value = values[row];
                if (double.IsNaN(value))
                {
                    y1[row] = double.NaN;
                    y2[row] = double.NaN;
                    continue;
                }

                if (Offset is StackOffset.Diverging && value < 0)
                {
                    y1[row] = negative;
                    negative += value;
                    y2[row] = negative;
                }
                else
                {
                    y1[row] = positive;
                    positive += value;
                    y2[row] = positive;
                }

                total += Math.Abs(value);
            }

            if (Offset is StackOffset.Expand && total > 0)
            {
                foreach (var row in stack)
                {
                    y1[row] /= total;
                    y2[row] /= total;
                }
            }
            else if (Offset is StackOffset.Silhouette)
            {
                var shift = positive / 2;
                foreach (var row in stack)
                {
                    y1[row] -= shift;
                    y2[row] -= shift;
                }
            }
        }

        var result = data.Select([.. Enumerable.Range(0, data.Count)]);
        var kind = Offset is StackOffset.Expand ? ChannelKind.Number : ValueFormats.GetAmountKind(y.Kind);
        result.Y = null;
        result.Y1 = ChannelValues.FromNumbers(y1, kind);
        result.Y2 = ChannelValues.FromNumbers(y2, kind);
        return result;
    }

    /// <summary>
    /// Adds a point to each area for the x values of the other series between two of its rows, so that the areas above
    /// follow all its corners: an area without this point would go straight, over the area under it.
    /// </summary>
    private static (MarkData Data, ChannelValues Y) AddMissingPoints(MarkData data, ChannelValues x, ChannelValues y)
    {
        // The x values in the order of the axis: the order of the numbers, or the order the categories appear
        var positions = GroupByX(x, data.Count).Where(rows => !x.IsMissing(rows[0])).Select(rows => rows[0]);
        if (x.IsContinuous)
        {
            positions = positions.OrderBy(row => x.Numbers[row]);
        }

        var firstRows = positions.ToArray();
        var ranks = new Dictionary<(double Number, string? Category), int>(firstRows.Length);
        for (var i = 0; i < firstRows.Length; i++)
        {
            ranks.Add(x.GetGroupKey(firstRows[i]), i);
        }

        var added = new List<(int Position, double Y)>?[data.Count];
        var count = 0;
        foreach (var rows in MarkData.GroupBy(data.Count, data.SeriesKey))
        {
            // The rows of a series may not be in the order of the axis: an x value between two of them can be the one of a third
            var own = rows.Where(row => !x.IsMissing(row)).Select(row => ranks[x.GetGroupKey(row)]).ToHashSet();
            for (var i = 1; i < rows.Count; i++)
            {
                var (previous, next) = (rows[i - 1], rows[i]);
                if (double.IsNaN(y.Numbers[previous]) || double.IsNaN(y.Numbers[next]) || x.IsMissing(previous) || x.IsMissing(next))
                    continue;

                var (start, end) = (ranks[x.GetGroupKey(previous)], ranks[x.GetGroupKey(next)]);
                var direction = Math.Sign(end - start);
                for (var rank = start + direction; rank != end && direction is not 0; rank += direction)
                {
                    if (own.Contains(rank))
                        continue;

                    var ratio = (GetPosition(rank) - GetPosition(start)) / (GetPosition(end) - GetPosition(start));
                    var value = Interpolate(data.AreaCurve, y.Numbers[previous], y.Numbers[next], ratio);
                    if (double.IsNaN(value))
                        continue;

                    own.Add(rank);
                    (added[previous] ??= []).Add((firstRows[rank], value));
                    count++;
                    if (count > MaxMissingPoints)
                        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The stacked areas have too many series and x values: more than {MaxMissingPoints:N0} points would be added to the series that have no row for the x values of the others. Group the x values, or draw fewer series."));
                }
            }
        }

        if (count is 0)
            return (data, y);

        var sources = new List<int>(data.Count + count);
        var xRows = new List<int>(data.Count + count);
        var values = new List<double>(data.Count + count);
        for (var i = 0; i < data.Count; i++)
        {
            sources.Add(i);
            xRows.Add(i);
            values.Add(y.Numbers[i]);
            foreach (var (row, value) in added[i] ?? [])
            {
                sources.Add(i);
                xRows.Add(row);
                values.Add(value);
            }
        }

        var result = data.Select(sources);
        result.X = x.Select(xRows);
        return (result, ChannelValues.FromNumbers([.. values], y.Kind));

        double GetPosition(int rank) => x.IsContinuous ? x.Numbers[firstRows[rank]] : rank;

        // The value the area has between two rows, so that the added point does not change its shape
        static double Interpolate(Curve curve, double previous, double next, double ratio) => curve switch
        {
            Curve.StepAfter => previous,
            Curve.StepBefore => next,
            Curve.Step => ratio < 0.5 ? previous : next,
            _ => ((1 - ratio) * previous) + (ratio * next),
        };
    }

    internal static List<List<int>> GroupByX(ChannelValues x, int count, ChannelValues? group = null)
    {
        var groups = new List<List<int>>();
        var indexes = new Dictionary<((double Number, string? Category) X, string? Group), int>();
        for (var i = 0; i < count; i++)
        {
            var key = (x.GetGroupKey(i), group?.GetCategory(i));
            if (!indexes.TryGetValue(key, out var index))
            {
                index = groups.Count;
                indexes.Add(key, index);
                groups.Add([]);
            }

            groups[index].Add(i);
        }

        return groups;
    }

    private List<int> GetSeriesOrder(List<List<int>> series, double[] values, ChannelValues x)
    {
        var order = Enumerable.Range(0, series.Count).ToList();
        var sums = series.Select(rows => rows.Sum(row => double.IsNaN(values[row]) ? 0 : values[row])).ToArray();
        switch (Order)
        {
            case StackOrder.Ascending:
                return [.. order.OrderBy(index => sums[index])];
            case StackOrder.Descending:
                return [.. order.OrderByDescending(index => sums[index])];
            case StackOrder.InsideOut:
                {
                    // The position of the peak of each series, in the order of the x values
                    var xOrder = GroupByX(x, values.Length).Select((rows, index) => (rows, index)).SelectMany(item => item.rows.Select(row => (row, item.index))).ToDictionary(item => item.row, item => item.index);
                    var peaks = series.Select(rows => rows.Count is 0 ? 0 : xOrder[rows.MaxBy(row => double.IsNaN(values[row]) ? double.NegativeInfinity : values[row])]).ToArray();
                    var byPeak = order.OrderBy(index => peaks[index]).ToList();
                    var top = new List<int>();
                    var bottom = new List<int>();
                    double topSum = 0;
                    double bottomSum = 0;
                    foreach (var index in byPeak)
                    {
                        if (topSum < bottomSum)
                        {
                            top.Add(index);
                            topSum += sums[index];
                        }
                        else
                        {
                            bottom.Add(index);
                            bottomSum += sums[index];
                        }
                    }

                    bottom.Reverse();
                    return [.. bottom, .. top];
                }

            default:
                return order;
        }
    }
}
