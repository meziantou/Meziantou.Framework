using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Geo.Tests;

namespace Meziantou.Framework.Geo.Benchmarks;

/// <summary>Reads GeoParquet files: many small geometries, a few large ones, and the encodings and codecs of the files written by pyarrow.</summary>
[MemoryDiagnoser]
public class GeoReaderBenchmarks
{
    private byte[] _points = [];
    private byte[] _countries = [];
    private Dictionary<string, byte[]> _generated = [];

    [GlobalSetup]
    public void Setup()
    {
        const int PointCount = 20_000;
        _points = Build([.. Enumerable.Range(0, PointCount).Select(i => ParquetFileBuilder.Point((i % 360) - 180, (i % 180) - 90))]);
        _countries = Build([.. BenchmarkData.Countries.Select(feature => WellKnownBinary.Write(feature.Geometry!))]);
        _generated = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "TestData", "generated"), "*.parquet").ToDictionary(path => Path.GetFileNameWithoutExtension(path), File.ReadAllBytes, StringComparer.Ordinal);

        static byte[] Build(byte[][] geometries) => new ParquetFileBuilder(ParquetFileBuilder.Geo).AddRowGroup(geometries.Length, ParquetFileBuilder.Geometry(geometries)).Build();
    }

    [Benchmark]
    public Task<GeoFeatureCollection> GeoParquet_ReadPoints() => Read(_points);

    [Benchmark]
    public Task<GeoFeatureCollection> GeoParquet_ReadCountries() => Read(_countries);

    [Benchmark]
    [Arguments("uncompressed-v1")]
    [Arguments("plain-v1")]
    [Arguments("snappy-v2")]
    [Arguments("delta-v2")]
    [Arguments("split-v1")]
    [Arguments("pages-v1")]
    public Task<GeoFeatureCollection> GeoParquet_ReadGenerated(string file) => Read(_generated[file]);

    private static Task<GeoFeatureCollection> Read(byte[] data) => GeoParquet.ReadAsync(new MemoryStream(data, writable: false));
}
