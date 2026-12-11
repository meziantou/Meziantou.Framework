using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Geo;

namespace Meziantou.Framework.Charts.Benchmarks;

[MemoryDiagnoser]
public class GeoMarkBenchmarks
{
    private List<GeoFeature> _countries = null!;

    [GlobalSetup]
    public void Setup()
    {
        _countries = [.. GeoJson.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "countries-110m.geojson")))];
    }

    // A choropleth of the 177 countries of the world, with the outline of the globe
    [Benchmark]
    public string Choropleth()
    {
        var plot = new Plot
        {
            Width = 800,
            Height = 420,
            Coordinates = new GeoCoordinates { Projection = new EqualEarthProjection(), Outline = true },
        };
        plot.Add(new GeoMark<GeoFeature>(_countries, country => country.Geometry) { Fill = country => (string?)country.Properties["name"] });
        return plot.ToSvg();
    }
}
