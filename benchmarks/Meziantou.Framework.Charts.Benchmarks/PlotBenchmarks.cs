using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Charts.Benchmarks;

[MemoryDiagnoser]
public class PlotBenchmarks
{
    private (double X, double Y)[] _points = null!;
    private (string Category, string Group, string Series, int Value)[] _sales = null!;

    [GlobalSetup]
    public void Setup()
    {
        // The points of a deterministic sequence, spread over the unit square
        _points = [.. Enumerable.Range(0, 20_000).Select(i => (i * 0.754877666 % 1, i * 0.569840291 % 1))];
        _sales = [.. Enumerable.Range(0, 12_000).Select(i => ("c" + (i % 40), "g" + (i / 40 % 3), "s" + (i / 120 % 5), (i * 7 % 23) + 1))];
    }

    [Benchmark]
    public string Line()
    {
        var plot = new Plot();
        plot.Add(new LineMark<int>(Enumerable.Range(0, 50_000), x: i => i, y: i => i % 17));
        return plot.ToSvg();
    }

    [Benchmark]
    public string MovingAverage()
    {
        var plot = new Plot();
        plot.Add(new LineMark<int>(Enumerable.Range(0, 50_000), x: i => i, y: i => i % 17) { Transform = new WindowTransform { Size = 5_000 } });
        return plot.ToSvg();
    }

    // The totals of 12,000 rows, as stacks side by side
    [Benchmark]
    public string GroupedAndStackedBars()
    {
        var plot = new Plot();
        plot.Add(new BarMark<(string Category, string Group, string Series, int Value)>(_sales, x: sale => sale.Category, y: sale => sale.Value)
        {
            Group = sale => sale.Group,
            Fill = sale => sale.Series,
            Transform = new CompositeTransform(new GroupTransform(), new StackTransform()),
        });
        return plot.ToSvg();
    }

    // Many links to a single node
    [Benchmark]
    public string SankeyStar()
    {
        var plot = new Plot();
        plot.Add(new SankeyMark<int>(Enumerable.Range(0, 2_500), source: i => "s" + i, target: _ => "T", value: i => i + 1));
        return plot.ToSvg();
    }

    [Benchmark]
    public string SankeyLayers()
    {
        var plot = new Plot();
        plot.Add(new SankeyMark<int>(Enumerable.Range(0, 400), source: i => i % 80, target: i => (i % 80) + 20 + (i % 7), value: i => (i % 9) + 1));
        return plot.ToSvg();
    }

    [Benchmark]
    public string Chord()
    {
        var plot = new Plot();
        plot.Add(new ChordMark<int>(Enumerable.Range(0, 2_000), source: i => "s" + i, target: i => "t" + i, value: _ => 1) { ShowLabels = false });
        return plot.ToSvg();
    }

    [Benchmark]
    [Arguments(200)]
    [Arguments(2_000)]
    public string Network(int nodes)
    {
        var plot = new Plot();
        plot.Add(new NetworkMark<int>(Enumerable.Range(1, nodes - 1), source: i => i, target: i => i / 2) { ShowLabels = false });
        return plot.ToSvg();
    }

    [Benchmark]
    public string Contours()
    {
        var plot = new Plot();
        plot.Add(new ContourMark<(double X, double Y)>(_points, x: point => point.X, y: point => point.Y));
        return plot.ToSvg();
    }

    [Benchmark]
    public string Violins()
    {
        var plot = new Plot();
        plot.Add(new ViolinMark<(double X, double Y)>(_points, x: point => (int)(point.X * 10), y: point => point.Y));
        return plot.ToSvg();
    }

    [Benchmark]
    public string FacetGrid()
    {
        var plot = new Plot();
        plot.Add(new DotMark<int>(Enumerable.Range(0, 2_500), x: i => i, y: i => i) { FacetX = i => i % 50, FacetY = i => i / 50 });
        return plot.ToSvg();
    }
}
