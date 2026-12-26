namespace Meziantou.Framework.Charts;

/// <summary>
/// Combines the rows that share an x value, a series and a group of bars (<see cref="BarMark{T}.Group"/>) into one row,
/// whose y value is reduced from theirs (sum, mean, count...). The other channels come from the first of these rows.
/// </summary>
public sealed class GroupTransform : Transform
{
    /// <summary>Gets or sets how the y values are combined. The default is <see cref="GroupReducer.Sum"/>.</summary>
    public GroupReducer Reducer { get; set; }

    internal override MarkData Apply(MarkData data)
    {
        if (data.X is null)
            return data;

        var y = data.GetAmounts();
        var keys = new Dictionary<((double Number, string? Category) X, string? Series, string? Group), int>();
        var groups = new List<List<int>>();
        var series = data.SeriesKey;
        for (var i = 0; i < data.Count; i++)
        {
            var key = (data.X.GetGroupKey(i), series?.GetCategory(i), data.Group?.GetCategory(i));
            if (!keys.TryGetValue(key, out var group))
            {
                group = groups.Count;
                keys.Add(key, group);
                groups.Add([]);
            }

            groups[group].Add(i);
        }

        var result = data.Select([.. groups.Select(group => group[0])]);
        var reduced = new double[groups.Count];
        for (var g = 0; g < groups.Count; g++)
        {
            var values = y is not null ? groups[g].Select(row => y.Numbers[row]).Where(value => !double.IsNaN(value)).ToArray() : [];
            reduced[g] = Reduce(Reducer, groups[g].Count, values);
        }

        result.Y = ChannelValues.FromNumbers(reduced, GetKind(Reducer, y));
        result.Y1 = null;
        result.Y2 = null;
        return result;
    }

    /// <summary>The kind of the reduced values: the mean of dates is a date, but their number or their sum is not.</summary>
    internal static ChannelKind GetKind(GroupReducer reducer, ChannelValues? values)
    {
        return reducer switch
        {
            GroupReducer.Count => ChannelKind.Number,
            GroupReducer.Sum => ValueFormats.GetAmountKind(values?.Kind ?? ChannelKind.Number),
            _ => values?.Kind ?? ChannelKind.Number,
        };
    }

    internal static double Reduce(GroupReducer reducer, int count, double[] values)
    {
        if (reducer is GroupReducer.Count)
            return count;

        if (values.Length is 0)
            return reducer is GroupReducer.Sum ? 0 : double.NaN;

        return reducer switch
        {
            GroupReducer.Mean => values.Average(),
            GroupReducer.Min => values.Min(),
            GroupReducer.Max => values.Max(),
            GroupReducer.Median => BoxStatistics.Quantile(BoxStatistics.ToSortedArray(values), 0.5),
            _ => values.Sum(),
        };
    }
}
