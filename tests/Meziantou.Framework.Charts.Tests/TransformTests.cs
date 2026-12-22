namespace Meziantou.Framework.Charts.Tests;

public sealed class TransformTests
{
    private static MarkData CreateStackData()
    {
        return new MarkData(4)
        {
            X = ChannelValues.FromCategories(["a", "a", "b", "b"]),
            Y = ChannelValues.FromNumbers([1, 2, 3, -4]),
            Fill = ChannelValues.FromCategories(["s1", "s2", "s1", "s2"]),
        };
    }

    [Fact]
    public void Stack_Diverging()
    {
        var result = new StackTransform().Apply(CreateStackData());
        Assert.Null(result.Y);
        Assert.Equal([0, 1, 0, 0], result.Y1!.Numbers);
        Assert.Equal([1, 3, 3, -4], result.Y2!.Numbers);
    }

    [Fact]
    public void Stack_None()
    {
        var result = new StackTransform { Offset = StackOffset.None }.Apply(CreateStackData());
        Assert.Equal([0, 1, 0, 3], result.Y1!.Numbers);
        Assert.Equal([1, 3, 3, -1], result.Y2!.Numbers);
    }

    [Fact]
    public void Stack_Expand()
    {
        var data = CreateStackData();
        data.Y = ChannelValues.FromNumbers([1, 2, 3, 1]);
        var result = new StackTransform { Offset = StackOffset.Expand }.Apply(data);
        Assert.Equal([0, 1 / 3.0, 0, 0.75], result.Y1!.Numbers);
        Assert.Equal([1 / 3.0, 1, 0.75, 1], result.Y2!.Numbers);
    }

    [Fact]
    public void Stack_Silhouette()
    {
        var data = CreateStackData();
        data.Y = ChannelValues.FromNumbers([1, 2, 3, 1]);
        var result = new StackTransform { Offset = StackOffset.Silhouette }.Apply(data);
        Assert.Equal([-1.5, -0.5, -2, 1], result.Y1!.Numbers);
        Assert.Equal([-0.5, 1.5, 1, 2], result.Y2!.Numbers);
    }

    [Theory]
    [InlineData(StackOrder.Given, new[] { 0.0, 1, 0, 3 })]
    [InlineData(StackOrder.Ascending, new[] { 2.0, 0, 1, 0 })]
    [InlineData(StackOrder.Descending, new[] { 0.0, 1, 0, 3 })]
    [InlineData(StackOrder.InsideOut, new[] { 2.0, 0, 1, 0 })]
    public void Stack_Order(StackOrder order, double[] expectedY1)
    {
        var data = new MarkData(4)
        {
            X = ChannelValues.FromNumbers([1, 1, 2, 2]),
            Y = ChannelValues.FromNumbers([1, 2, 3, 1]),
            Series = ChannelValues.FromCategories(["s1", "s2", "s1", "s2"]),
        };
        var result = new StackTransform { Order = order, Offset = StackOffset.None }.Apply(data);
        Assert.Equal(expectedY1, result.Y1!.Numbers);
    }

    [Fact]
    public void Stack_KeepsMissingValuesMissingAndIgnoresOtherData()
    {
        var data = new MarkData(2) { X = ChannelValues.FromCategories(["a", "a"]), Y = ChannelValues.FromNumbers([double.NaN, 2]) };
        var result = new StackTransform().Apply(data);
        Assert.True(double.IsNaN(result.Y1!.Numbers[0]));
        Assert.Equal(2, result.Y2!.Numbers[1]);

        var categories = new MarkData(1) { X = ChannelValues.FromCategories(["a"]), Y = ChannelValues.FromCategories(["b"]) };
        Assert.Same(categories, new StackTransform().Apply(categories));
    }

    [Fact]
    public void Stack_SignedZerosAreTheSamePosition()
    {
        var data = new MarkData(2) { X = ChannelValues.FromNumbers([0d, -0d]), Y = ChannelValues.FromNumbers([1, 2]) };
        var result = new StackTransform().Apply(data);
        Assert.Equal([0, 1], result.Y1!.Numbers);
        Assert.Equal([1, 3], result.Y2!.Numbers);
        Assert.Equal("0", data.X.GetCategory(1));
    }

    [Theory]
    [InlineData(1e16)]
    [InlineData(-1e16)]
    [InlineData(9007199254740993)]
    [InlineData(double.MaxValue)]
    [InlineData(double.MinValue)]
    public void Bin_LargeIdenticalValues(double value)
    {
        var edges = new BinTransform().ComputeEdges([value, value]);
        Assert.HasCount(2, edges);
        Assert.True(edges[0] < edges[1]);
        Assert.InRange(value, edges[0], edges[1]);
        Assert.All(edges, edge => Assert.True(double.IsFinite(edge)));

        var data = new MarkData(2) { X = ChannelValues.FromNumbers([value, value]) };
        Assert.Equal([2], new BinTransform().Apply(data).Y2!.Numbers);

        var plot = new Plot();
        plot.Add(new RectMark<double>([value, value]) { X = x => x, Transform = new BinTransform() });
        Assert.NotNull(plot.CreateScene());
    }

    [Fact]
    public void Bin_LargeCloseValuesHaveDistinctEdges()
    {
        var edges = new BinTransform { Count = 10 }.ComputeEdges([1e16, 1e16 + 2]);
        Assert.Equal([1e16, 1e16 + 2], edges);
    }

    [Fact]
    public void Bin_SturgesWithNiceEdges()
    {
        var transform = new BinTransform();
        var values = Enumerable.Range(0, 100).Select(i => (double)i).ToArray();
        Assert.Equal([0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100], transform.ComputeEdges(values));

        var data = new MarkData(values.Length) { X = ChannelValues.FromNumbers(values) };
        var result = transform.Apply(data);
        Assert.Equal(10, result.Count);
        Assert.All(result.Y2!.Numbers, count => Assert.Equal(10, count));
        Assert.All(result.Y1!.Numbers, count => Assert.Equal(0, count));
        Assert.Equal("[90, 100]: 10", result.Titles![^1]);
    }

    [Fact]
    public void Bin_ThresholdRules()
    {
        var values = SampleData.Normal(1000, 0, 1, seed: 7);
        var scott = new BinTransform { Thresholds = BinThresholds.Scott }.ComputeEdges(values);
        var freedman = new BinTransform { Thresholds = BinThresholds.FreedmanDiaconis }.ComputeEdges(values);
        var count = new BinTransform { Count = 4 }.ComputeEdges(values);
        Assert.InRange(scott.Length - 1, 10, 40);
        Assert.InRange(freedman.Length - 1, 10, 40);
        Assert.InRange(count.Length - 1, 3, 8);
        Assert.Equal([4.5, 5.5], new BinTransform().ComputeEdges([5, 5]));
        Assert.Equal([0, 1], new BinTransform().ComputeEdges([double.NaN]));
    }

    [Fact]
    public void Bin_FindBin()
    {
        double[] edges = [0, 10, 20];
        Assert.Equal(0, BinTransform.FindBin(edges, 0));
        Assert.Equal(0, BinTransform.FindBin(edges, 9.99));
        Assert.Equal(1, BinTransform.FindBin(edges, 10));
        Assert.Equal(1, BinTransform.FindBin(edges, 20));
        Assert.Equal(-1, BinTransform.FindBin(edges, 20.1));
        Assert.Equal(-1, BinTransform.FindBin(edges, -1));
        Assert.Equal(-1, BinTransform.FindBin(edges, double.NaN));
    }

    [Fact]
    public void Bin_ExplicitEdgesAndGroups()
    {
        var data = new MarkData(4) { X = ChannelValues.FromNumbers([1, 2, 6, 7]), Fill = ChannelValues.FromCategories(["a", "a", "b", "b"]) };
        var result = new BinTransform { Edges = [0, 5, 10] }.Apply(data);
        Assert.Equal(4, result.Count);
        Assert.Equal([2, 0, 0, 2], result.Y2!.Numbers);
        Assert.Equal(["a", "a", "b", "b"], result.Fill!.Categories);

        var categories = new MarkData(1) { X = ChannelValues.FromCategories(["a"]) };
        Assert.Same(categories, new BinTransform().Apply(categories));
    }

    [Fact]
    public void KernelDensity_Gaussian()
    {
        // A single value: the density of the standard normal distribution
        Assert.Equal(1 / Math.Sqrt(2 * Math.PI), KernelDensity.Estimate([0], 1, 0), 1e-12);
        Assert.Equal(Math.Exp(-0.5) / Math.Sqrt(2 * Math.PI), KernelDensity.Estimate([0], 1, 1), 1e-12);
        Assert.Equal(Math.Exp(-0.5) / Math.Sqrt(2 * Math.PI) / 2, KernelDensity.Estimate([0], 2, 2), 1e-12);

        // The average of the kernels of two values
        Assert.Equal((1 + Math.Exp(-2)) / (2 * Math.Sqrt(2 * Math.PI)), KernelDensity.Estimate([0, 2], 1, 0), 1e-12);

        var (x, density) = KernelDensity.Evaluate([0], 1, -1, 1, 3);
        Assert.Equal([-1, 0, 1], x);
        Assert.Equal(density[0], density[2], 1e-12);
        Assert.HasCount(2, KernelDensity.Evaluate([0], 1, 0, 1, 1).X);
    }

    [Fact]
    public void KernelDensity_Silverman()
    {
        // σ = 1.2910 (sample standard deviation), IQR / 1.34 = 1.1194: 0.9 × 1.1194 × 4^(-1/5)
        double[] values = [1, 2, 3, 4];
        Assert.Equal(0.9 * (1.5 / 1.34) * Math.Pow(4, -0.2), KernelDensity.SilvermanBandwidth(values), 1e-12);
        Assert.Equal(0.9 * 0.5 * Math.Pow(2, -0.2), KernelDensity.SilvermanBandwidth([5, 5]), 1e-12);
        Assert.Equal(0.9, KernelDensity.SilvermanBandwidth([0]), 1e-12);
        Assert.Equal(1, KernelDensity.SilvermanBandwidth([]));

        // With a zero interquartile range, the standard deviation
        double[] spiky = [0, 0, 0, 0, 0, 0, 10];
        var deviation = Math.Sqrt(spiky.Sum(value => Math.Pow(value - spiky.Average(), 2)) / 6);
        Assert.Equal(0.9 * deviation * Math.Pow(7, -0.2), KernelDensity.SilvermanBandwidth(spiky), 1e-12);
    }

    [Fact]
    public void Density_PerSeries()
    {
        var data = new MarkData(4) { X = ChannelValues.FromNumbers([0, 1, 10, double.NaN]), Fill = ChannelValues.FromCategories(["a", "a", "b", "c"]) };
        var result = new DensityTransform { Bandwidth = 1, Samples = 5, Cut = 2 }.Apply(data);
        Assert.Equal(10, result.Count);
        Assert.Equal([-2, -0.75, 0.5, 1.75, 3], result.X!.Numbers[..5]);
        Assert.Equal(["a", "a", "a", "a", "a", "b", "b", "b", "b", "b"], result.Fill!.Categories);
        Assert.Equal(KernelDensity.Estimate([0, 1], 1, 0.5), result.Y!.Numbers[2], 1e-12);

        var categories = new MarkData(1) { X = ChannelValues.FromCategories(["a"]) };
        Assert.Same(categories, new DensityTransform().Apply(categories));
    }

    [Fact]
    public void Regression_Linear()
    {
        #region Charts_RegressionFit
        // The textbook example: a slope of 0.6, an intercept of 2.2, and 60% of the variance explained
        var fit = Regression.Fit([(1, 2), (2, 4), (3, 5), (4, 4), (5, 5)]);
        Assert.Equal(2.2, fit.Coefficients[0], 1e-12);
        Assert.Equal(0.6, fit.Coefficients[1], 1e-12);
        Assert.Equal(0.6, fit.RSquared, 1e-12);
        Assert.Equal(5.2, fit.Evaluate(5), 1e-12);
        Assert.Equal("y = 0.6x + 2.2 (R² = 0.6)", fit.ToString());
        #endregion
    }

    [Fact]
    public void Regression_Polynomials()
    {
        var parabola = Regression.Fit([(-1, 1), (0, 0), (1, 1), (2, 4), (double.NaN, 5)], degree: 2);
        Assert.Equal([0, 0, 1], parabola.Coefficients.Select(value => Math.Round(value, 9, MidpointRounding.AwayFromZero) + 0).ToArray());
        Assert.Equal(1, parabola.RSquared, 1e-12);
        Assert.Equal(2, parabola.Degree);
        Assert.Equal("y = x^2 (R² = 1)", parabola.ToString());

        // Large x values, such as years, stay accurate: the x values are centered before solving
        var years = Regression.Fit(Enumerable.Range(2000, 11).Select(year => ((double)year, Math.Pow(year - 2000, 2) - 3)), degree: 2);
        Assert.Equal(97, years.Evaluate(2010), 1e-6);

        var constant = Regression.Fit([(0, 1), (1, 3)], degree: 0);
        Assert.Equal(2, constant.Coefficients[0], 1e-12);
        Assert.Equal("y = 2 (R² = 0)", constant.ToString());
        Assert.Equal("y = -x + 1 (R² = 1)", Regression.Fit([(0, 1), (1, 0)]).ToString());
        Assert.Equal("y = 0 (R² = 1)", Regression.Fit([(0, 0), (1, 0)], degree: 0).ToString());
        Assert.Equal(1, Regression.Fit([(0, 5), (1, 5)]).RSquared);

        Assert.Throws<ArgumentException>("points", () => Regression.Fit([(1, 1), (1, 2)]));
        Assert.Throws<ArgumentOutOfRangeException>("degree", () => Regression.Fit([], degree: 11));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new RegressionTransform { Degree = -1 });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new RegressionTransform { Samples = 1 });
    }

    [Fact]
    public void Regression_LargeCoordinates()
    {
        var fit = Regression.Fit([(1_000_000_000, 0), (1_000_000_001, 1), (1_000_000_002, 4)], degree: 2);
        Assert.Equal(1, fit.RSquared, 1e-12);
        Assert.Equal(0, fit.Evaluate(1_000_000_000), 1e-9);
        Assert.Equal(1, fit.Evaluate(1_000_000_001), 1e-9);
        Assert.Equal(4, fit.Evaluate(1_000_000_002), 1e-9);

        var start = TimeFormats.ToMilliseconds(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var data = new MarkData(3) { X = ChannelValues.FromNumbers([start, start + 1, start + 2], ChannelKind.Time), Y = ChannelValues.FromNumbers([0, 1, 4]) };
        var curve = new RegressionTransform { Degree = 2, Samples = 3 }.Apply(data);
        Assert.Equal(0, curve.Y!.Numbers[0], 1e-9);
        Assert.Equal(1, curve.Y.Numbers[1], 1e-9);
        Assert.Equal(4, curve.Y.Numbers[2], 1e-9);
    }

    [Fact]
    public void Regression_Transform()
    {
        var data = new MarkData(7)
        {
            X = ChannelValues.FromNumbers([0, 1, 2, 0, 1, 2, 5]),
            Y = ChannelValues.FromNumbers([1, 3, 5, 0, 1, 4, 9]),
            Stroke = ChannelValues.FromCategories(["a", "a", "a", "b", "b", "b", "c"]),
        };
        var lines = new RegressionTransform().Apply(data);
        Assert.Equal(4, lines.Count);
        Assert.Equal([1, 5, -0.333333333, 3.666666667], lines.Y!.Numbers.Select(value => Math.Round(value, 9, MidpointRounding.AwayFromZero)).ToArray());
        Assert.Equal(["a", "a", "b", "b"], lines.Stroke!.Categories);
        Assert.Equal("y = 2x + 1 (R² = 1)", lines.Titles![0]);

        var curves = new RegressionTransform { Degree = 2, Samples = 5 }.Apply(data);
        Assert.Equal(10, curves.Count);
        var categories = new MarkData(1) { X = ChannelValues.FromCategories(["a"]), Y = ChannelValues.FromNumbers([1]) };
        Assert.Same(categories, new RegressionTransform().Apply(categories));
    }

    [Theory]
    [InlineData(WindowAnchor.Middle, 3, new[] { 1.5, 2, 3, 4, 4.5 })]
    [InlineData(WindowAnchor.End, 3, new[] { 1, 1.5, 2, 3, 4 })]
    [InlineData(WindowAnchor.Start, 3, new[] { 2, 3, 4, 4.5, 5 })]
    [InlineData(WindowAnchor.Middle, 2, new[] { 1.5, 2.5, 3.5, 4.5, 5 })]
    [InlineData(WindowAnchor.Middle, 1, new[] { 1.0, 2, 3, 4, 5 })]
    public void Window_Anchors(WindowAnchor anchor, int size, double[] expected)
    {
        var data = new MarkData(5) { Y = ChannelValues.FromNumbers([1, 2, 3, 4, 5]) };
        Assert.Equal(expected, new WindowTransform { Anchor = anchor, Size = size }.Apply(data).Y!.Numbers);
    }

    [Theory]
    [InlineData(WindowAnchor.Start, new[] { 2, 2.5, 3 })]
    [InlineData(WindowAnchor.Middle, new[] { 2.0, 2, 2 })]
    [InlineData(WindowAnchor.End, new[] { 1, 1.5, 2 })]
    public void Window_LargerThanTheSeries(WindowAnchor anchor, double[] expected)
    {
        var data = new MarkData(3) { Y = ChannelValues.FromNumbers([1, 2, 3]) };
        Assert.Equal(expected, new WindowTransform { Anchor = anchor, Size = int.MaxValue }.Apply(data).Y!.Numbers);
    }

    [Fact]
    public void Window_SeriesReducersAndMissingValues()
    {
        var data = new MarkData(6)
        {
            Y = ChannelValues.FromNumbers([1, double.NaN, 3, 10, 20, 30]),
            Series = ChannelValues.FromCategories(["a", "a", "a", "b", "b", "b"]),
        };
        Assert.Equal([1, 2, 3, 15, 20, 25], new WindowTransform().Apply(data).Y!.Numbers);
        Assert.Equal([1, 4, 3, 30, 60, 50], new WindowTransform { Reducer = GroupReducer.Sum }.Apply(data).Y!.Numbers);
        Assert.Equal([2, 3, 2, 2, 3, 2], new WindowTransform { Reducer = GroupReducer.Count }.Apply(data).Y!.Numbers);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new WindowTransform { Size = 0 });
        var categories = new MarkData(1) { Y = ChannelValues.FromCategories(["a"]) };
        Assert.Same(categories, new WindowTransform().Apply(categories));
    }

    [Fact]
    public void Quantile_R7()
    {
        double[] values = [1, 2, 3, 4];
        Assert.Equal(1.75, BoxStatistics.Quantile(values, 0.25));
        Assert.Equal(2.5, BoxStatistics.Quantile(values, 0.5));
        Assert.Equal(3.25, BoxStatistics.Quantile(values, 0.75));
        Assert.Equal(1, BoxStatistics.Quantile(values, -1));
        Assert.Equal(4, BoxStatistics.Quantile(values, 2));
        Assert.True(double.IsNaN(BoxStatistics.Quantile([], 0.5)));
    }

    [Fact]
    public void BoxSummary_TukeyWhiskers()
    {
        var summary = BoxStatistics.Summarize([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 100, double.NaN])!;
        Assert.Equal(11, summary.Count);
        Assert.Equal(3.5, summary.LowerQuartile);
        Assert.Equal(6, summary.Median);
        Assert.Equal(8.5, summary.UpperQuartile);
        Assert.Equal(1, summary.LowerWhisker);
        Assert.Equal(10, summary.UpperWhisker);
        Assert.Equal([100], summary.Outliers);
        Assert.Null(BoxStatistics.Summarize([]));
    }

    [Fact]
    public void Quantile_InfiniteAndHugeValues()
    {
        Assert.Equal(2, BoxStatistics.Quantile([1, 2, double.PositiveInfinity], 0.5));
        Assert.Equal(double.NegativeInfinity, BoxStatistics.Quantile([double.NegativeInfinity, 1], 0.5));
        Assert.Equal(double.PositiveInfinity, BoxStatistics.Quantile([double.PositiveInfinity, double.PositiveInfinity], 0.5));
        Assert.Equal(0, BoxStatistics.Quantile([-1e308, 1e308], 0.5));
        Assert.True(double.IsNaN(BoxStatistics.Quantile([double.NegativeInfinity, double.PositiveInfinity], 0.5)));
    }

    [Fact]
    public void BoxSummary_InfiniteValues()
    {
        var summary = BoxStatistics.Summarize([double.NegativeInfinity])!;
        Assert.Equal(double.NegativeInfinity, summary.Median);
        Assert.Equal(double.NegativeInfinity, summary.LowerWhisker);
        Assert.Equal(double.NegativeInfinity, summary.UpperWhisker);
        Assert.Empty(summary.Outliers);

        summary = BoxStatistics.Summarize([1, 2, 3, 4, double.PositiveInfinity])!;
        Assert.Equal(3, summary.Median);
        Assert.Equal(1, summary.LowerWhisker);
        Assert.Equal(4, summary.UpperWhisker);
        Assert.Equal([double.PositiveInfinity], summary.Outliers);
    }

    [Theory]
    [InlineData(GroupReducer.Sum, 6)]
    [InlineData(GroupReducer.Mean, 2)]
    [InlineData(GroupReducer.Count, 4)]
    [InlineData(GroupReducer.Min, 1)]
    [InlineData(GroupReducer.Max, 3)]
    [InlineData(GroupReducer.Median, 2)]
    public void Group_Reducers(GroupReducer reducer, double expected)
    {
        var data = new MarkData(5)
        {
            X = ChannelValues.FromCategories(["a", "a", "a", "a", "b"]),
            Y = ChannelValues.FromNumbers([1, 2, 3, double.NaN, 10]),
        };
        var result = new GroupTransform { Reducer = reducer }.Apply(data);
        Assert.Equal(2, result.Count);
        Assert.Equal(expected, result.Y!.Numbers[0]);
        Assert.Equal(["a", "b"], result.X!.Categories);
    }

    [Fact]
    public void Group_KeysWithTheSameConcatenation()
    {
        var data = new MarkData(2)
        {
            X = ChannelValues.FromCategories(["a\u001Fb", "a"]),
            Y = ChannelValues.FromNumbers([1, 2]),
            Series = ChannelValues.FromCategories(["c", "b\u001Fc"]),
        };
        Assert.Equal([1, 2], new GroupTransform().Apply(data).Y!.Numbers);
    }

    [Fact]
    public void Group_TimesInTheSameMinute()
    {
        var time = new DateTime(2026, 1, 1, 12, 0, 1, DateTimeKind.Utc);
        var times = ChannelValues.FromObjects([time, time.AddSeconds(1), time.AddMilliseconds(1), time.AddMicroseconds(1), new DateTimeOffset(time).ToOffset(TimeSpan.FromHours(2))]);
        var data = new MarkData(5) { X = times, Y = ChannelValues.FromNumbers([1, 2, 3, 4, 5]) };
        Assert.Equal([6, 2, 3, 4], new GroupTransform().Apply(data).Y!.Numbers);

        // The series, the facets and the bands use the categories of the times
        Assert.Equal(["2026-01-01 12:00:01", "2026-01-01 12:00:02", "2026-01-01 12:00:01.001", "2026-01-01 12:00:01.000001", "2026-01-01 12:00:01"], times.ToCategorical().Categories);
        Assert.HasCount(4, MarkData.GroupBy(5, times));
    }

    [Fact]
    public void Group_EmptyGroups()
    {
        Assert.Equal(0, GroupTransform.Reduce(GroupReducer.Sum, 1, []));
        Assert.True(double.IsNaN(GroupTransform.Reduce(GroupReducer.Mean, 1, [])));
        var noX = new MarkData(1);
        Assert.Same(noX, new GroupTransform().Apply(noX));
    }

    [Fact]
    public void Cumulative_RunningTotalsPerSeries()
    {
        var data = new MarkData(5)
        {
            Y = ChannelValues.FromNumbers([1, 2, double.NaN, 3, 10]),
            Series = ChannelValues.FromCategories(["a", "a", "a", "a", "b"]),
        };
        var result = new CumulativeTransform().Apply(data);
        Assert.Equal([0, 1, 3, 3, 0], result.Y1!.Numbers);
        Assert.Equal([1, 3, 3, 6, 10], result.Y2!.Numbers);

        var (y1, y2) = CumulativeTransform.Accumulate([5, -2, 0], [[0, 1, 2]], [false, false, true]);
        Assert.Equal([0, 5, 0], y1);
        Assert.Equal([5, 3, 3], y2);

        var categories = new MarkData(1) { Y = ChannelValues.FromCategories(["a"]) };
        Assert.Same(categories, new CumulativeTransform().Apply(categories));
    }

    [Fact]
    public void ChannelValues_ConvertObjects()
    {
        var numbers = ChannelValues.FromObjects([1, 2.5f, 3m, 4L, (short)5, (byte)6, (sbyte)7, 8u, 9ul, (ushort)10, (Half)11, (Int128)12, (UInt128)13, new System.Numerics.BigInteger(14), null, double.NaN]);
        Assert.Equal(ChannelKind.Number, numbers.Kind);
        Assert.Equal(14, numbers.Numbers[13]);
        Assert.True(numbers.IsMissing(14));
        Assert.True(numbers.IsMissing(15));

        var times = ChannelValues.FromObjects([new DateOnly(1970, 1, 2), new DateTime(1970, 1, 1, 0, 0, 1, DateTimeKind.Utc), new DateTimeOffset(1970, 1, 1, 1, 0, 0, TimeSpan.FromHours(1)), new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Local)]);
        Assert.Equal(ChannelKind.Time, times.Kind);
        Assert.Equal(86_400_000, times.Numbers[0]);
        Assert.Equal(1000, times.Numbers[1]);
        Assert.Equal(0, times.Numbers[2]);
        Assert.Equal("1970-01-02", times.GetCategory(0));

        var mixed = ChannelValues.FromObjects([1, "a", true, DayOfWeek.Monday, 2.5, new DateOnly(2024, 1, 2), new object(), float.NaN, Guid.Empty]);
        Assert.Equal(ChannelKind.Category, mixed.Kind);
        Assert.Equal(["1", "a", "true", "Monday", "2.5", "2024-01-02", "System.Object", null, "00000000-0000-0000-0000-000000000000"], mixed.Categories);
        Assert.True(double.IsNaN(mixed.GetNumber(0)));
        Assert.Same(mixed, mixed.ToCategorical());
        Assert.Equal(["1", null], ChannelValues.FromNumbers([1, double.NaN]).ToCategorical().Categories);
        Assert.Null(ChannelValues.FromNumbers([double.NaN], ChannelKind.Time).GetCategory(0));
        Assert.Equal(["2", "1"], ChannelValues.FromObjects(["1", "2"]).Select([1, 0]).Categories);
        Assert.Equal(ChannelKind.Number, ChannelValues.FromObjects([null, null]).Kind);
        Assert.Equal("2,024", NumberFormats.Default(2024));
        Assert.Equal("2024", ChannelValues.FromObjects([2024]).GetCategory(0));
        Assert.Equal([null, "a"], ChannelValues.FromObjects([Half.NaN, "a"]).Categories);
    }

#if NET11_0_OR_GREATER
    [Fact]
    public void ChannelValues_ConvertIeee754Objects()
    {
        var numbers = ChannelValues.FromObjects([
            (System.Numerics.BFloat16)1.5f,
            System.Numerics.Decimal32.Parse("2.25", System.Globalization.CultureInfo.InvariantCulture),
            System.Numerics.Decimal64.Parse("-3.5", System.Globalization.CultureInfo.InvariantCulture),
            System.Numerics.Decimal128.Parse("4.125", System.Globalization.CultureInfo.InvariantCulture),
            System.Numerics.Decimal64.NaN,
            System.Numerics.BFloat16.NaN,
        ]);

        Assert.Equal(ChannelKind.Number, numbers.Kind);
        Assert.Equal([1.5, 2.25, -3.5, 4.125], numbers.Numbers[..4]);
        Assert.True(numbers.IsMissing(4));
        Assert.True(numbers.IsMissing(5));

        var mixed = ChannelValues.FromObjects([System.Numerics.Decimal128.Parse("0.5", System.Globalization.CultureInfo.InvariantCulture), System.Numerics.Decimal32.NaN, "a"]);
        Assert.Equal(["0.5", null, "a"], mixed.Categories);
    }
#endif

    [Fact]
    public void MarkData_SelectAndGroupBy()
    {
        var data = new MarkData(3)
        {
            X = ChannelValues.FromNumbers([1, 2, 3]),
            Text = ["a", "b", "c"],
            Titles = ["x", "y", "z"],
            State = 1,
        };
        data.Extra["e"] = ChannelValues.FromNumbers([7, 8, 9]);
        data.ExtraX.Add(ChannelValues.FromNumbers([0]));
        var selected = data.Select([2, 0]);
        Assert.Equal([3, 1], selected.X!.Numbers);
        Assert.Equal(["c", "a"], selected.Text);
        Assert.Equal(["z", "x"], selected.Titles);
        Assert.Equal([9, 7], selected.Extra["e"].Numbers);
        Assert.Single(selected.ExtraX);

        Assert.Equal([[0, 2], [1]], MarkData.GroupBy(3, ChannelValues.FromCategories(["a", "b", "a"])));
        Assert.Equal([[0, 1, 2]], MarkData.GroupBy(3, key: null));
        Assert.Equal([[0, 1]], MarkData.GroupBy(2, ChannelValues.FromCategories([null, null])));
    }

    [Fact]
    public void Composite_StacksTheTotals()
    {
        #region Charts_CompositeTransform
        (string Quarter, string Product, int Amount)[] sales =
        [
            ("Q1", "Fruits", 10), ("Q1", "Fruits", 20), ("Q1", "Vegetables", 5),
            ("Q2", "Fruits", 15), ("Q2", "Vegetables", 10), ("Q2", "Vegetables", 10),
        ];
        var plot = new Plot { Title = "Sales by quarter" };
        plot.Add(new BarMark<(string Quarter, string Product, int Amount)>(sales, x: sale => sale.Quarter, y: sale => sale.Amount)
        {
            Fill = sale => sale.Product,

            // The total of each product, then the totals on top of each other
            Transform = new CompositeTransform(new GroupTransform(), new StackTransform()),
        });

        var svg = plot.ToSvg();
        #endregion

        Assert.Contains("Vegetables", svg, StringComparison.Ordinal);

        var data = new MarkData(6)
        {
            X = ChannelValues.FromCategories([.. sales.Select(sale => sale.Quarter)]),
            Y = ChannelValues.FromNumbers([.. sales.Select(sale => (double)sale.Amount)]),
            Fill = ChannelValues.FromCategories([.. sales.Select(sale => sale.Product)]),
        };
        var result = new CompositeTransform(new GroupTransform(), new StackTransform()).Apply(data);
        Assert.Equal([0, 30, 0, 15], result.Y1!.Numbers);
        Assert.Equal([30, 35, 15, 35], result.Y2!.Numbers);

        Assert.Same(data, new CompositeTransform().Apply(data));
        Assert.Throws<ArgumentNullException>("transforms", () => new CompositeTransform(null!));
        Assert.Throws<ArgumentException>("transforms", () => new CompositeTransform(new StackTransform(), null!));
    }

    [Fact]
    public void Composite_CumulativeHistogram()
    {
        var data = new MarkData(5) { X = ChannelValues.FromNumbers([1, 2, 2, 3, 4]) };
        var result = new CompositeTransform(new BinTransform { Edges = [0, 2, 3, 5] }, new CumulativeTransform { FromZero = true }).Apply(data);
        Assert.Equal([0, 0, 0], result.Y1!.Numbers);
        Assert.Equal([1, 3, 5], result.Y2!.Numbers);
        Assert.Equal(["[0, 2): 1", "[2, 3): 3", "[3, 5]: 5"], result.Titles);

        var smooth = new CompositeTransform(new BinTransform { Edges = [0, 2, 3, 5] }, new WindowTransform { Size = 3 }).Apply(data);
        Assert.Equal([1.5, 5 / 3.0, 2], (smooth.Y ?? smooth.Y2)!.Numbers);
        Assert.Equal(["[0, 2): 1.5", "[2, 3): 1.66667", "[3, 5]: 2"], smooth.Titles);
    }

    [Fact]
    public void Stack_OfEachSubgroup()
    {
        var data = CreateStackData();
        data.X = ChannelValues.FromCategories(["a", "a", "a", "a"]);
        data.Y = ChannelValues.FromNumbers([1, 2, 3, 4]);
        data.Group = ChannelValues.FromCategories(["g1", "g1", "g2", "g2"]);
        var result = new StackTransform().Apply(data);
        Assert.Equal([0, 1, 0, 3], result.Y1!.Numbers);
        Assert.Equal([1, 3, 3, 7], result.Y2!.Numbers);

        var totals = new GroupTransform().Apply(data);
        Assert.Equal(4, totals.Count);
        Assert.Equal(["g1", "g1", "g2", "g2"], totals.Group!.Categories);
    }

    [Fact]
    public void Stack_AddsThePointsAnAreaDoesNotHave()
    {
        var data = new MarkData(5)
        {
            X = ChannelValues.FromNumbers([0, 1, 4, 0, 4]),
            Y = ChannelValues.FromNumbers([1, 5, 1, 1, 5]),
            Fill = ChannelValues.FromCategories(["a", "a", "a", "b", "b"]),
            IsArea = true,
        };
        var result = new StackTransform().Apply(data);
        Assert.Equal([0, 1, 4, 0, 1, 4], result.X!.Numbers);
        Assert.Equal([0, 0, 0, 1, 5, 1], result.Y1!.Numbers);
        Assert.Equal([1, 5, 1, 2, 7, 6], result.Y2!.Numbers);

        // The added points follow the steps of the area
        data.X = ChannelValues.FromNumbers([0, 1, 4, 0, 4]);
        foreach (var (curve, value) in ((Curve, double)[])[(Curve.StepAfter, 1), (Curve.StepBefore, 5), (Curve.Step, 1), (Curve.Linear, 2), (Curve.MonotoneX, 2)])
        {
            data.AreaCurve = curve;
            result = new StackTransform().Apply(data);
            Assert.Equal(5 + value, result.Y2!.Numbers[4]);
        }

        // Bars have a shape per row: nothing to add
        data.IsArea = false;
        Assert.Equal(5, new StackTransform().Apply(data).Count);
    }

    [Fact]
    public void Stack_AddsNoPointToAnAreaWhoseRowsAreNotSorted()
    {
        var data = new MarkData(3) { X = ChannelValues.FromNumbers([0, 2, 1]), Y = ChannelValues.FromNumbers([1, 1, 1]), IsArea = true };
        var result = new StackTransform().Apply(data);
        Assert.Equal([0, 2, 1], result.X!.Numbers);
        Assert.Equal([1, 1, 1], result.Y2!.Numbers);

        // The x value of the other series is between two pairs of rows: it is added once
        data = new MarkData(4)
        {
            X = ChannelValues.FromNumbers([0, 2, 1, 1.5]),
            Y = ChannelValues.FromNumbers([1, 1, 1, 1]),
            Fill = ChannelValues.FromCategories(["a", "a", "a", "b"]),
            IsArea = true,
        };
        result = new StackTransform().Apply(data);
        Assert.Equal([0, 1.5, 2, 1, 1.5], result.X!.Numbers);
        Assert.Equal([1, 1, 1, 1, 2], result.Y2!.Numbers);
    }

    [Fact]
    public void Cumulative_PerColor()
    {
        foreach (var stroke in (bool[])[true, false])
        {
            var names = ChannelValues.FromCategories(["a", "b", "a", "b"]);
            var data = new MarkData(4) { Y = ChannelValues.FromNumbers([10, 100, 10, 100]), Stroke = stroke ? names : null, Fill = stroke ? null : names };
            Assert.Equal([10, 100, 20, 200], new CumulativeTransform().Apply(data).Y2!.Numbers);
        }
    }

    [Fact]
    public void Bin_SeriesOfEveryChannel()
    {
        foreach (var channel in (string[])["Fill", "Stroke", "Series"])
        {
            var names = ChannelValues.FromCategories(["odd", "even", "odd", "even"]);
            var data = new MarkData(4)
            {
                X = ChannelValues.FromNumbers([1, 2, 3, 4]),
                Fill = channel is "Fill" ? names : null,
                Stroke = channel is "Stroke" ? names : null,
                Series = channel is "Series" ? names : null,
            };
            var result = new BinTransform { Edges = [0, 2, 5] }.Apply(data);
            Assert.Equal([1, 1, 0, 2], result.Y2!.Numbers);
            Assert.Equal(["odd", "odd", "even", "even"], (result.Fill ?? result.Stroke ?? result.Series)!.Categories);
        }
    }

    [Fact]
    public void Bin_EdgesAreValidated()
    {
        Assert.Throws<ArgumentException>("value", () => new BinTransform { Edges = [6, 0, 3] });
        Assert.Throws<ArgumentException>("value", () => new BinTransform { Edges = [0, 0, 3] });
        Assert.Throws<ArgumentException>("value", () => new BinTransform { Edges = [0, double.NaN] });
        Assert.Throws<ArgumentException>("value", () => new BinTransform { Edges = [0, double.PositiveInfinity] });
        Assert.Null(new BinTransform { Edges = null }.Edges);
    }

    [Theory]
    [InlineData(1e5)]
    [InlineData(1e9)]
    [InlineData(1e300)]
    public void Bin_AnOutlierDoesNotMakeMillionsOfBins(double outlier)
    {
        double[] values = [.. Enumerable.Range(0, 1000).Select(i => i / 1000.0), outlier];
        Assert.InRange(new BinTransform { Thresholds = BinThresholds.FreedmanDiaconis }.ComputeEdges(values).Length, 2, 2_001);
        Assert.InRange(new BinTransform { Thresholds = BinThresholds.Scott }.ComputeEdges(values).Length, 2, 2_001);
        Assert.InRange(new BinTransform { Count = int.MaxValue }.ComputeEdges(values).Length, 2, 20_001);
    }

    [Fact]
    public void Bin_EdgesOfTimesAndDurations()
    {
        var start = TimeFormats.ToMilliseconds(new DateTime(2024, 1, 31, 12, 0, 0, DateTimeKind.Utc));
        const double Day = 86_400_000;

        // Every other day, across the end of a month
        var days = new BinTransform { Count = 8 }.ComputeEdges([start, start + (14 * Day)], ChannelKind.Time);
        Assert.All(days, edge => Assert.Equal(0, edge % Day));
        Assert.Single(days.Skip(1).Zip(days, (next, previous) => next - previous).Distinct());
        Assert.Equal([start - (Day / 2), start + (Day / 2)], new BinTransform().ComputeEdges([start], ChannelKind.Time));

        var durations = new BinTransform { Count = 4 }.ComputeEdges([10_000, 110_000], ChannelKind.Duration);
        Assert.Equal([0, 30_000, 60_000, 90_000, 120_000], durations);
    }

    [Fact]
    public void Window_LargeWindowsMatchTheDirectComputation()
    {
        var values = Enumerable.Range(0, 500).Select(i => i % 11 is 0 ? double.NaN : (i * 37 % 101) - 50.0).ToArray();
        var data = new MarkData(values.Length) { Y = ChannelValues.FromNumbers(values) };
        foreach (var size in (int[])[1, 2, 7, 64, 1000])
        {
            foreach (var anchor in Enum.GetValues<WindowAnchor>())
            {
                foreach (var reducer in Enum.GetValues<GroupReducer>())
                {
                    var actual = new WindowTransform { Size = size, Anchor = anchor, Reducer = reducer }.Apply(data).Y!.Numbers;
                    for (var i = 0; i < values.Length; i++)
                    {
                        var first = anchor switch { WindowAnchor.Start => i, WindowAnchor.End => i - size + 1, _ => i - ((size - 1) / 2) };
                        var window = Enumerable.Range(first, size).Where(index => index >= 0 && index < values.Length).Select(index => values[index]).ToArray();
                        var expected = GroupTransform.Reduce(reducer, window.Length, [.. window.Where(value => !double.IsNaN(value))]);
                        Assert.Equal(expected, actual[i], 1e-9);
                    }
                }
            }
        }
    }

    [Fact]
    public void KernelDensity_IgnoresOnlyTheNegligiblePoints()
    {
        var values = Enumerable.Range(0, 300).Select(i => i * 7919 % 1000 / 10.0).ToArray();
        Array.Sort(values);
        foreach (var bandwidth in (double[])[0.1, 2, 50])
        {
            foreach (var x in (double[])[-20, 0, 33.3, 100, 140])
            {
                var expected = values.Sum(value => Math.Exp(-0.5 * Math.Pow((x - value) / bandwidth, 2))) / (values.Length * bandwidth * Math.Sqrt(2 * Math.PI));
                Assert.Equal(expected, KernelDensity.Estimate(values, bandwidth, x), 1e-15);
            }
        }

        double[] ys = [.. values.Reverse().Select(value => value * 3)];
        var (grid, x0, stepX, y0, stepY) = KernelDensity.Evaluate2D(values, ys, 3, 5, size: 20);
        for (var i = 0; i < grid.Length; i++)
        {
            var (x, y) = (x0 + (i % 20 * stepX), y0 + (i / 20 * stepY));
            var expected = values.Zip(ys, (vx, vy) => Math.Exp(-0.5 * (Math.Pow((x - vx) / 3, 2) + Math.Pow((y - vy) / 5, 2)))).Sum() / (values.Length * 2 * Math.PI * 15);
            Assert.Equal(expected, grid[i], 1e-15);
        }
    }

    [Fact]
    public void ChannelValues_LargeIntegersStayDistinct()
    {
        var ids = ChannelValues.FromObjects([1234567890123456788L, 1234567890123456789L, 1UL, 1, 1.0, 12345678901234567890.5m]);
        Assert.Equal(["1234567890123456788", "1234567890123456789", "1", "1", "1", "12345678901234567890.5"], Enumerable.Range(0, 6).Select(ids.GetCategory).ToArray());
    }

    [Fact]
    public void ChannelValues_Durations()
    {
        var durations = ChannelValues.FromObjects([TimeSpan.FromSeconds(90), null, TimeSpan.Zero]);
        Assert.Equal(ChannelKind.Duration, durations.Kind);
        Assert.Equal([90_000, double.NaN, 0], durations.Numbers);
        Assert.Equal("00:01:30", durations.GetCategory(0));
        var times = ChannelValues.FromObjects([new TimeOnly(13, 30)]);
        Assert.Equal(ChannelKind.TimeOfDay, times.Kind);
        Assert.Equal("13:30", times.GetCategory(0));

        // Two kinds of values are categories
        Assert.False(ChannelValues.FromObjects([TimeSpan.Zero, 1]).IsContinuous);
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(0.5, "0.5 ms")]
    [InlineData(250, "250 ms")]
    [InlineData(1500, "1.5 s")]
    [InlineData(60_000, "1 min")]
    [InlineData(90_000, "1:30")]
    [InlineData(-90_000, "-1:30")]
    [InlineData(3_600_000, "1 h")]
    [InlineData(5_400_000, "1:30:00")]
    [InlineData(172_800_000, "2 d")]
    [InlineData(176_461_000, "2 d 1:01:01")]
    public void DurationFormats_UseTheUnitOfTheDuration(double milliseconds, string expected)
    {
        Assert.Equal(expected, DurationFormats.Format(milliseconds));
    }

    [Fact]
    public void MarkData_FacetsAndNullSeries()
    {
        Assert.Equal([[0, 2], [1, 3]], MarkData.GroupBy(4, ChannelValues.FromCategories([null, "", null, ""])));

        var data = new MarkData(4) { X = ChannelValues.FromNumbers([1, 2, 3, 4]), FacetX = ChannelValues.FromCategories(["a", "b", "a", null]), FacetY = ChannelValues.FromCategories(["c", "c", "d", "d"]) };
        Assert.Equal([1], data.ForFacet("a", "c").X!.Numbers);
        Assert.Equal([1, 3], data.ForFacet("a", yKey: null).X!.Numbers);
        Assert.Equal(0, data.ForFacet("b", "d").Count);
        Assert.Same(data, data.ForFacet("a", "c").Whole);
        var computed = 0;
        Assert.Equal(4, data.ForFacet("a", "c").GetShared("count", whole => { computed++; return whole.Count; }));
        Assert.Equal(4, data.ForFacet("b", "c").GetShared("count", whole => { computed++; return whole.Count; }));
        Assert.Equal(1, computed);
    }
}
