namespace Meziantou.Framework.Charts;

/// <summary>The rows of a mark once its channels are evaluated and its transform applied: one column per channel.</summary>
internal sealed class MarkData
{
    private Dictionary<string, object>? _shared;
    private Dictionary<(string? X, string? Y), MarkData>? _facets;
    private (bool ByX, bool ByY) _facetKey;

    public MarkData(int count)
    {
        Count = count;
        Whole = this;
    }

    public int Count { get; }

    public ChannelValues? X { get; set; }

    public ChannelValues? X1 { get; set; }

    public ChannelValues? X2 { get; set; }

    public ChannelValues? Y { get; set; }

    public ChannelValues? Y1 { get; set; }

    public ChannelValues? Y2 { get; set; }

    public ChannelValues? Fill { get; set; }

    public ChannelValues? Stroke { get; set; }

    public ChannelValues? Size { get; set; }

    /// <summary>The grouping of the rows into series (lines, stacks), when it differs from the color.</summary>
    public ChannelValues? Series { get; set; }

    /// <summary>The subgroups of the bands of grouped bars.</summary>
    public ChannelValues? Group { get; set; }

    public string?[]? Text { get; set; }

    /// <summary>The facet of each row on the horizontal facet axis (the columns).</summary>
    public ChannelValues? FacetX { get; set; }

    /// <summary>The facet of each row on the vertical facet axis (the rows of the grid).</summary>
    public ChannelValues? FacetY { get; set; }

    /// <summary>A list of numbers per row, for the marks that summarize their data (the outliers of a box plot...).</summary>
    public IReadOnlyList<double>[]? Sets { get; set; }

    /// <summary>Columns specific to a mark, which no scale reads (the open and close prices of candlesticks...).</summary>
    public Dictionary<string, ChannelValues> Extra { get; } = new(StringComparer.Ordinal);

    /// <summary>State specific to a mark, computed when its rows are prepared.</summary>
    public object? State { get; set; }

    /// <summary>Gets a value that indicates whether each series is a shape through all its rows whose top and bottom must follow the other series when they are stacked (areas), rather than a shape per row.</summary>
    public bool IsArea { get; set; }

    /// <summary>How the points of the areas are joined, which gives the value of an area between two of its rows.</summary>
    public Curve AreaCurve { get; set; }

    /// <summary>The start of the tooltips that a transform computes, before the value of the row: the transforms that change the value update these tooltips.</summary>
    public string?[]? TitlePrefixes { get; set; }

    /// <summary>All the rows of the mark: this instance, unless it only has the rows of a facet.</summary>
    public MarkData Whole { get; private init; }

    public string?[]? Titles { get; set; }

    /// <summary>The <c>data-*</c> attributes of each row, validated and formatted.</summary>
    public KeyValuePair<string, string>[]?[]? DataAttributes { get; set; }

    /// <summary>Values the x scale must include, besides the rows (box plot outliers...).</summary>
    public List<ChannelValues> ExtraX { get; } = [];

    /// <summary>Values the y scale must include, besides the rows.</summary>
    public List<ChannelValues> ExtraY { get; } = [];

    /// <summary>Categories or numbers the color scale must include, besides the rows.</summary>
    public List<ChannelValues> ExtraColor { get; } = [];

    /// <summary>The key of the series of a row: <see cref="Series"/>, then the colors.</summary>
    public ChannelValues? SeriesKey => Series ?? Fill ?? Stroke;

    /// <summary>The value of each row: its y value, or the length of its interval of y values once a transform made one (the count of a bin, the part of a stack).</summary>
    public ChannelValues? GetAmounts()
    {
        if (Y is not null)
            return Y is { IsContinuous: true } ? Y : null;

        if (Y2 is not { IsContinuous: true } end || Y1 is { IsContinuous: false })
            return null;

        if (Y1 is not { } start)
            return end;

        var amounts = new double[Count];
        for (var i = 0; i < amounts.Length; i++)
        {
            amounts[i] = end.Numbers[i] - start.Numbers[i];
        }

        return ChannelValues.FromNumbers(amounts, ValueFormats.GetAmountKind(end.Kind));
    }

    /// <summary>Updates the tooltips a transform computed, once another one changed the value of the rows.</summary>
    public void UpdateTitles(ChannelValues values)
    {
        if (TitlePrefixes is { } prefixes)
        {
            Titles = [.. prefixes.Select((prefix, index) => prefix + ValueFormats.Format(values.Numbers[index], values.Kind))];
        }
    }

    /// <summary>Returns a value computed from all the rows of the mark, which its facets share: it is computed once.</summary>
    public TValue GetShared<TValue>(string name, Func<MarkData, TValue> compute)
        where TValue : notnull
    {
        Whole._shared ??= new Dictionary<string, object>(StringComparer.Ordinal);
        if (Whole._shared.TryGetValue(name, out var value))
            return (TValue)value;

        var result = compute(Whole);
        Whole._shared.Add(name, result);
        return result;
    }

    public MarkData Select(IReadOnlyList<int> indices) => Select(indices, whole: null);

    private MarkData Select(IReadOnlyList<int> indices, MarkData? whole)
    {
        var result = whole is null ? new MarkData(indices.Count) : new MarkData(indices.Count) { Whole = whole };
        SelectChannels(result, indices);
        return result;
    }

    private void SelectChannels(MarkData result, IReadOnlyList<int> indices)
    {
        result.X = X?.Select(indices);
        result.X1 = X1?.Select(indices);
        result.X2 = X2?.Select(indices);
        result.Y = Y?.Select(indices);
        result.Y1 = Y1?.Select(indices);
        result.Y2 = Y2?.Select(indices);
        result.Fill = Fill?.Select(indices);
        result.Stroke = Stroke?.Select(indices);
        result.Size = Size?.Select(indices);
        result.Series = Series?.Select(indices);
        result.Group = Group?.Select(indices);
        result.Text = Select(Text, indices);
        result.Titles = Select(Titles, indices);
        result.TitlePrefixes = Select(TitlePrefixes, indices);
        result.IsArea = IsArea;
        result.AreaCurve = AreaCurve;
        result.DataAttributes = Select(DataAttributes, indices);
        result.FacetX = FacetX?.Select(indices);
        result.FacetY = FacetY?.Select(indices);
        result.Sets = Sets is null ? null : [.. indices.Select(index => Sets[index])];
        foreach (var (name, values) in Extra)
        {
            result.Extra[name] = values.Select(indices);
        }

        result.ExtraX.AddRange(ExtraX);
        result.ExtraY.AddRange(ExtraY);
        result.ExtraColor.AddRange(ExtraColor);
    }

    /// <summary>The rows of a cell of the facet grid. A mark without facet channels is in every cell.</summary>
    public MarkData ForFacet(string? xKey, string? yKey)
    {
        var byX = FacetX is not null && xKey is not null;
        var byY = FacetY is not null && yKey is not null;
        if (!byX && !byY)
            return this;

        // The rows are divided once for all the cells of the grid
        if (_facets is null || _facetKey != (byX, byY))
        {
            _facetKey = (byX, byY);
            _facets = [];
            var rows = new Dictionary<(string?, string?), List<int>>();
            for (var i = 0; i < Count; i++)
            {
                var rowKey = (byX ? FacetX!.GetCategory(i) : null, byY ? FacetY!.GetCategory(i) : null);
                if (!rows.TryGetValue(rowKey, out var list))
                {
                    list = [];
                    rows.Add(rowKey, list);
                }

                list.Add(i);
            }

            foreach (var (rowKey, list) in rows)
            {
                _facets.Add(rowKey, Select(list, Whole));
            }
        }

        var key = (byX ? xKey : null, byY ? yKey : null);
        if (!_facets.TryGetValue(key, out var facet))
        {
            facet = Select([], Whole);
            _facets.Add(key, facet);
        }

        return facet;
    }

    /// <summary>Joins the rows of several parts of a mark, prepared separately (one per facet).</summary>
    public static MarkData Concat(IReadOnlyList<MarkData> parts)
    {
        var result = new MarkData(parts.Sum(part => part.Count))
        {
            X = ConcatChannel(parts, part => part.X),
            X1 = ConcatChannel(parts, part => part.X1),
            X2 = ConcatChannel(parts, part => part.X2),
            Y = ConcatChannel(parts, part => part.Y),
            Y1 = ConcatChannel(parts, part => part.Y1),
            Y2 = ConcatChannel(parts, part => part.Y2),
            Fill = ConcatChannel(parts, part => part.Fill),
            Stroke = ConcatChannel(parts, part => part.Stroke),
            Size = ConcatChannel(parts, part => part.Size),
            Series = ConcatChannel(parts, part => part.Series),
            Group = ConcatChannel(parts, part => part.Group),
            FacetX = ConcatChannel(parts, part => part.FacetX),
            FacetY = ConcatChannel(parts, part => part.FacetY),
            Text = ConcatArrays(parts, part => part.Text),
            Titles = ConcatArrays(parts, part => part.Titles),
            DataAttributes = ConcatArrays(parts, part => part.DataAttributes),
            Sets = parts.Any(part => part.Sets is not null) ? [.. parts.SelectMany(part => part.Sets ?? Enumerable.Repeat<IReadOnlyList<double>>([], part.Count))] : null,
        };

        foreach (var name in parts.SelectMany(part => part.Extra.Keys).Distinct(StringComparer.Ordinal))
        {
            result.Extra[name] = ConcatChannel(parts, part => part.Extra.GetValueOrDefault(name))!;
        }

        foreach (var part in parts)
        {
            result.ExtraX.AddRange(part.ExtraX);
            result.ExtraY.AddRange(part.ExtraY);
            result.ExtraColor.AddRange(part.ExtraColor);
        }

        return result;
    }

    private static ChannelValues? ConcatChannel(IReadOnlyList<MarkData> parts, Func<MarkData, ChannelValues?> selector)
    {
        // The parts come from the same channel, so they share a kind; a part without the channel has missing values
        var channels = parts.Select(part => (Channel: selector(part), part.Count)).ToList();
        return channels.TrueForAll(channel => channel.Channel is null) ? null : ChannelValues.Concat(channels);
    }

    private static TValue?[]? ConcatArrays<TValue>(IReadOnlyList<MarkData> parts, Func<MarkData, TValue?[]?> selector)
        where TValue : class
    {
        if (parts.All(part => selector(part) is null))
            return null;

        return [.. parts.SelectMany(part => selector(part) ?? new TValue?[part.Count])];
    }

    /// <summary>Returns the rows of each series, divided by the subgroups of the grouped bars when there are some.</summary>
    public List<List<int>> GroupBySeries()
    {
        if (Group is null)
            return GroupBy(Count, SeriesKey);

        if (SeriesKey is not { } series)
            return GroupBy(Count, Group);

        var groups = new List<List<int>>();
        var indexes = new Dictionary<(string?, string?), int>();
        for (var i = 0; i < Count; i++)
        {
            var key = (series.GetCategory(i), Group.GetCategory(i));
            if (!indexes.TryGetValue(key, out var group))
            {
                group = groups.Count;
                indexes.Add(key, group);
                groups.Add([]);
            }

            groups[group].Add(i);
        }

        return groups;
    }

    /// <summary>Returns the rows grouped by a key, each group in the order of its rows, the groups in the order their first row appears.</summary>
    public static List<List<int>> GroupBy(int count, ChannelValues? key)
    {
        var groups = new List<List<int>>();
        if (key is null)
        {
            groups.Add([.. Enumerable.Range(0, count)]);
            return groups;
        }

        // The rows without a key are in a group of their own, apart from those whose key is an empty text
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        var missing = -1;
        for (var i = 0; i < count; i++)
        {
            var name = key.GetCategory(i);
            int group;
            if (name is null)
            {
                if (missing < 0)
                {
                    missing = groups.Count;
                    groups.Add([]);
                }

                group = missing;
            }
            else if (!indexes.TryGetValue(name, out group))
            {
                group = groups.Count;
                indexes.Add(name, group);
                groups.Add([]);
            }

            groups[group].Add(i);
        }

        return groups;
    }

    private static TValue?[]? Select<TValue>(TValue?[]? values, IReadOnlyList<int> indices)
        where TValue : class
    {
        if (values is null)
            return null;

        var result = new TValue?[indices.Count];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = values[indices[i]];
        }

        return result;
    }
}
