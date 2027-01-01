using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Geo.Internals.Parquet;

namespace Meziantou.Framework.Geo.Tests;

// The files of TestData come from the GeoParquet specification,
// https://github.com/opengeospatial/geoparquet/tree/76e3219b1cdf0250f87e62b2cdffd824163025f4 (Apache 2.0, see LICENSE.txt):
// test_data/data-<type>-encoding_wkb.parquet with the WKT of their geometries in data-<type>-wkt.csv, and examples/example.parquet,
// five countries of Natural Earth written by GeoPandas.
// The files of TestData/generated are written by pyarrow, the reference implementation of Parquet, with generate.py:
// every compression codec, data pages of versions 1 and 2, and the dictionary, delta and BYTE_STREAM_SPLIT encodings, with
// the values pyarrow reads from them in expected.json.
public sealed class GeoParquetTests
{
    private static string GetPath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    [Theory]
    [InlineData("point")]
    [InlineData("linestring")]
    [InlineData("polygon")]
    [InlineData("multipoint")]
    [InlineData("multilinestring")]
    [InlineData("multipolygon")]
    public async Task ReadAsync_MatchesWkt(string type)
    {
        var features = await GeoParquet.ReadAsync(GetPath($"data-{type}-encoding_wkb.parquet"), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal($"data-{type}-encoding_wkb", features.Name);

        // "col","geometry": the index of the row, then the WKT of the geometry, EMPTY, or nothing for null
        var rows = File.ReadAllLines(GetPath($"data-{type}-wkt.csv")).Skip(1).ToArray();
        Assert.HasCount(rows.Length, features);
        for (var i = 0; i < rows.Length; i++)
        {
            var separator = rows[i].IndexOf(',', StringComparison.Ordinal);
            Assert.Equal(long.Parse(rows[i][..separator], CultureInfo.InvariantCulture), Convert.ToInt64(features[i].Properties["col"], CultureInfo.InvariantCulture));
            var wkt = rows[i][(separator + 1)..].Trim('"');
            if (wkt.Length is 0 || wkt.EndsWith("EMPTY", StringComparison.Ordinal))
            {
                Assert.Null(features[i].Geometry);
            }
            else
            {
                Assert.Equal(WellKnownText.Format(WellKnownText.Parse(wkt)), WellKnownText.Format(features[i].Geometry!));
            }
        }
    }

    [Fact]
    public async Task ReadAsync_Example()
    {
        var countries = await GeoParquet.ReadAsync(GetPath("example.parquet"), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["Fiji", "Tanzania", "W. Sahara", "Canada", "United States of America"], countries.Select(country => (string?)country.Properties["name"]));
        var canada = countries[3];
        Assert.Equal("North America", canada.Properties["continent"]);
        Assert.Equal("CAN", canada.Properties["iso_a3"]);
        Assert.Equal(37_589_262.0, canada.Properties["pop_est"]); // A DOUBLE column
        Assert.Equal(1_736_425L, canada.Properties["gdp_md_est"]); // An INT64 column
        Assert.IsType<GeoMultiPolygon>(canada.Geometry);
        Assert.True(canada.Geometry.GetBounds()!.Value.North > 80);
        Assert.Null(canada.Id);
    }

    [Fact]
    public async Task ReadAsync_Bounds()
    {
        var northAmerica = new GeoBounds(West: -130, South: 25, East: -60, North: 60);
        var countries = await GeoParquet.ReadAsync(GetPath("example.parquet"), new GeoParquetReaderOptions { Bounds = northAmerica }, TestContext.Current.CancellationToken);
        Assert.Equal(["Canada", "United States of America"], countries.Select(country => (string?)country.Properties["name"]));
    }

    [Fact]
    public async Task ReadAsync_Invalid()
    {
        using var notParquet = new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]);
        await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(notParquet, cancellationToken: TestContext.Current.CancellationToken));

        var data = File.ReadAllBytes(GetPath("data-point-encoding_wkb.parquet"));
        using var truncated = new MemoryStream(data, 0, data.Length / 2);
        await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(truncated, cancellationToken: TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<ArgumentException>(() => GeoParquet.ReadAsync(GetPath("example.parquet"), new GeoParquetReaderOptions { GeometryColumn = "name" }, TestContext.Current.CancellationToken));

        // A Parquet file without the "geo" metadata
        await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(GetPath("generated/no-geo.parquet"), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadFeaturesAsync_MatchesReadAsync()
    {
        var expected = await GeoParquet.ReadAsync(GetPath("example.parquet"), cancellationToken: TestContext.Current.CancellationToken);
        expected.Name = null;
        var features = await GeoParquet.ReadFeaturesAsync(GetPath("example.parquet"), cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(GeoJson.Format(expected), GeoJson.Format(new GeoFeatureCollection(features)));
    }

    [Theory]
    [InlineData("uncompressed-v1")]
    [InlineData("snappy-v1")]
    [InlineData("snappy-v2")]
    [InlineData("gzip-v2")]
    [InlineData("brotli-v1")]
    [InlineData("lz4raw-v2")]
    [InlineData("zstd-v2")]
    [InlineData("plain-v1")]
    [InlineData("delta-v2")]
    [InlineData("split-v1")]
    [InlineData("pages-v1")]
    public async Task ReadAsync_MatchesPyArrow(string name)
    {
        var features = await GeoParquet.ReadAsync(GetPath($"generated/{name}.parquet"), cancellationToken: TestContext.Current.CancellationToken);
        using var expected = JsonDocument.Parse(File.ReadAllBytes(GetPath("generated/expected.json")));
        var rows = expected.RootElement.EnumerateArray().ToList();
        Assert.HasCount(rows.Count, features);
        for (var i = 0; i < rows.Count; i++)
        {
            var feature = features[i];
            foreach (var property in rows[i].EnumerateObject())
            {
                if (property.Name is "geometry")
                {
                    if (property.Value.ValueKind is JsonValueKind.Null)
                    {
                        Assert.Null(feature.Geometry);
                    }
                    else
                    {
                        Assert.Equal(WellKnownText.Format(WellKnownText.Parse(property.Value.GetString()!)), WellKnownText.Format(feature.Geometry!));
                    }
                }
                else if (property.Value.ValueKind is JsonValueKind.Null)
                {
                    Assert.DoesNotContain(property.Name, feature.Properties, message: $"Row {i}, column {property.Name}");
                }
                else
                {
                    AssertValue(property.Value.GetString()!, feature.Properties[property.Name], $"Row {i}, column {property.Name}");
                }
            }

            // The bbox structure and the list of strings are not properties
            Assert.DoesNotContain("bbox", feature.Properties);
            Assert.DoesNotContain("tags", feature.Properties);
        }

        Assert.IsType<sbyte>(features[0].Properties["i8"]);
        Assert.IsType<ulong>(features[0].Properties["u64"]);
        Assert.IsType<DateOnly>(features[0].Properties["day"]);
        Assert.Equal(DateTimeKind.Unspecified, ((DateTime)features[0].Properties["ts_ms"]!).Kind);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)features[0].Properties["ts_us_utc"]!).Kind);
        Assert.IsType<TimeOnly>(features[0].Properties["time_ms"]);
        Assert.IsType<decimal>(features[0].Properties["dec_wide"]);
    }

    [Fact]
    public async Task ReadAsync_CorruptedData_ThrowsFormatException()
    {
        // Every byte of the metadata and of the first pages of the file is changed in turn: the reader reports invalid data
        // as a FormatException (or a NotSupportedException for an unknown feature), never as another exception
        var data = File.ReadAllBytes(GetPath("generated/snappy-v2.parquet"));
        var offsets = Enumerable.Range(0, 2048).Concat(Enumerable.Range(data.Length - 4096, 4096));
        foreach (var offset in offsets)
        {
            var corrupted = (byte[])data.Clone();
            corrupted[offset] ^= 0x5A;
            using var stream = new MemoryStream(corrupted);
            try
            {
                await GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
            }
            catch (Exception ex) when (ex is FormatException or NotSupportedException)
            {
            }
        }

        foreach (var length in new[] { 0, 4, 8, 12, 100, data.Length / 2, data.Length - 9, data.Length - 1 })
        {
            using var truncated = new MemoryStream(data, 0, length);
            await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(truncated, cancellationToken: TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0x19 }, new byte[] { 0x19 })]
    [InlineData(new byte[] { 0x1A }, new byte[] { 0x1A })]
    [InlineData(new byte[] { 0x1B }, new byte[] { 0x01, 0xBB })]
    public async Task ReadAsync_DeeplyNestedMetadata_ThrowsFormatException(byte[] field, byte[] level)
    {
        // Field 1 of the metadata, which the reader skips, is a list holding a list, a set holding a set, or a map whose
        // keys are maps, a million levels deep
        var metadata = new List<byte>(field);
        for (var i = 0; i < 1_000_000; i++)
        {
            metadata.AddRange(level);
        }

        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, metadata.Count);
        using var stream = new MemoryStream([.. "PAR1"u8, .. metadata, .. length, .. "PAR1"u8]);
        var exception = await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("The metadata of the Parquet file is nested too deeply.", exception.Message);
    }

    [Fact]
    public async Task ReadFeaturesAsync_LargeFile_ReadsOneRowGroupAtATime()
    {
        // 24 row groups of 500 rows
        const int RowGroups = 24;
        const int Rows = 500;
        var data = File.ReadAllBytes(GetPath("generated/rowgroups.parquet"));
        var metadataLength = GetMetadataLength(data);
        var rowGroupLength = (data.Length - metadataLength) / RowGroups;
        using var stream = new CountingStream(data);
        var index = 0;
        await foreach (var feature in GeoParquet.ReadFeaturesAsync(stream, cancellationToken: TestContext.Current.CancellationToken))
        {
            // The columns of a row group are read when its first feature is returned, not before
            var rowGroup = index / Rows;
            Assert.True(stream.BytesRead < metadataLength + ((rowGroup + 2L) * rowGroupLength), $"Feature {index} was returned after reading {stream.BytesRead} bytes out of {data.Length}");
            Assert.Equal(index, feature.Properties["id"]);
            index++;
        }

        Assert.Equal(RowGroups * Rows, index);
    }

    [Fact]
    public async Task ReadFeaturesAsync_BboxCovering_SkipsTheRowGroupsOutsideOfTheBox()
    {
        var data = File.ReadAllBytes(GetPath("generated/rowgroups.parquet"));
        var metadataLength = GetMetadataLength(data);

        // The row group 10 has the longitudes from -30 to -25.1
        using var stream = new CountingStream(data);
        var features = await GeoParquet.ReadFeaturesAsync(stream, new GeoParquetReaderOptions { Bounds = new GeoBounds(-29.95, 0, -29.5, 1) }, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        Assert.NotEmpty(features);
        Assert.All(features, feature => Assert.Equal(10, (int)feature.Properties["id"]! / 500));
        Assert.True(stream.BytesRead < metadataLength + ((data.Length - metadataLength) / 10), $"{stream.BytesRead} bytes read out of {data.Length}");
    }

    [Theory]
    [InlineData("example.parquet", 120, -80, -120, 80)]
    [InlineData("example.parquet", 170, -80, -179, 80)]
    [InlineData("generated/rowgroups.parquet", 160, -1, -160, 1)]
    [InlineData("generated/rowgroups.parquet", 160, 1, -160, 2)]
    public async Task ReadAsync_BoundsAcrossTheAntimeridian_MatchesUnfilteredRead(string name, double west, double south, double east, double north)
    {
        var bounds = new GeoBounds(west, south, east, north);
        var all = await GeoParquet.ReadAsync(GetPath(name), cancellationToken: TestContext.Current.CancellationToken);
        var expected = new GeoFeatureCollection(all.Where(feature => feature.Geometry?.GetBounds() is { } featureBounds && bounds.Intersects(featureBounds)));
        var actual = await GeoParquet.ReadAsync(GetPath(name), new GeoParquetReaderOptions { Bounds = bounds }, TestContext.Current.CancellationToken);
        actual.Name = null;
        Assert.NotEmpty(actual);
        Assert.Equal(GeoJson.Format(expected), GeoJson.Format(actual));
    }

    [Theory]
    [InlineData(true, 160, -160, new[] { 1, 2, 3 })]
    [InlineData(false, 160, -160, new[] { 1, 2, 3 })]
    [InlineData(true, 175, -171, new[] { 2, 3 })]
    [InlineData(true, 171, -175, new[] { 1, 3 })]
    [InlineData(true, 171, 173, new[] { 1, 3 })]
    [InlineData(true, -179, -177, new[] { 3 })]
    public async Task ReadAsync_BoundsAndCoveringAcrossTheAntimeridian(bool withStatistics, double west, double east, int[] expected)
    {
        // With statistics, the geometry of the first row group is not valid: the test fails when it is not skipped
        using var stream = new MemoryStream(ParquetFileBuilder.Antimeridian(withStatistics));
        var features = await GeoParquet.ReadAsync(stream, new GeoParquetReaderOptions { Bounds = new GeoBounds(west, -1, east, 1) }, TestContext.Current.CancellationToken);
        Assert.Equal(expected, features.Select(feature => (int)feature.Properties["id"]!));
    }

    [Theory]
    [InlineData(170, 180)]
    [InlineData(180, 180)]
    [InlineData(-180, -180)]
    [InlineData(179, -179)]
    [InlineData(-180, 180)]
    public async Task ReadAsync_BoundsOnTheAntimeridian_MatchesUnfilteredRead(double west, double east)
    {
        // The points at the longitude -180 are on the same meridian as the longitude 180
        await AssertReadWithBounds(File.ReadAllBytes(GetPath("generated/rowgroups.parquet")), new GeoBounds(west, -1, east, 1), minimumCount: 3);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ReadAsync_BboxAcrossTheAntimeridian_HiddenByOtherRows(bool isFloat, bool withStatistics)
    {
        var data = ParquetFileBuilder.AntimeridianHiddenByOtherRows(isFloat, withStatistics);
        await AssertReadWithBounds(data, new GeoBounds(177, 0, 179, 1), minimumCount: 1);
        await AssertReadWithBounds(data, new GeoBounds(-179, 0, -177, 1), minimumCount: 1);
        await AssertReadWithBounds(data, new GeoBounds(9, 0, 11, 1), minimumCount: 1);
    }

    [Fact]
    public async Task ReadAsync_BoundsPastTheAntimeridian()
    {
        // The second point is not on the globe: it does not hide the first one, which is on the 180th meridian
        (GeoGeometry, GeoBounds)[] rows = [(new GeoPoint(new(-180, 0)), new(-180, 0, -180, 0)), (new GeoPoint(new(-181, 0)), new(-181, 0, -181, 0))];
        var data = ParquetFileBuilder.WithCovering([rows], isFloat: false, withStatistics: true);
        await AssertReadWithBounds(data, new GeoBounds(170, -1, 180, 1), minimumCount: 1);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "spherical")]
    [InlineData(true, "spherical")]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public async Task ReadAsync_Bounds_RandomFiles_MatchUnfilteredRead(bool isFloat, string? edges)
    {
        var edgeType = edges is null ? GeoEdgeType.Planar : GeoEdgeType.Geodesic;
        var random = new Random(42);
        for (var i = 0; i < 500; i++)
        {
            var rowGroups = Enumerable.Range(0, random.Next(1, 5)).Select(_ => CreateRowGroup(random)).ToArray();
            if (edges is not null)
            {
                rowGroups = [.. rowGroups.Select(rows => rows.Select(row => (row.Item1, row.Item1.GetBounds(edgeType)!.Value)).ToArray())];
            }

            var withStatistics = ParquetFileBuilder.WithCovering(rowGroups, isFloat, withStatistics: true, edges);
            var withoutStatistics = ParquetFileBuilder.WithCovering(rowGroups, isFloat, withStatistics: false, edges);
            for (var j = 0; j < 10; j++)
            {
                var (south, north) = (random.Next(-9, 10) * 10, random.Next(-9, 10) * 10);
                var bounds = new GeoBounds(CreateLongitude(random), Math.Min(south, north), CreateLongitude(random), Math.Max(south, north));
                await AssertReadWithBounds(withStatistics, bounds, minimumCount: 0, edgeType);
                await AssertReadWithBounds(withoutStatistics, bounds, minimumCount: 0, edgeType);
            }
        }

        static double CreateLongitude(Random random) => random.Next(4) is 0 ? (random.NextDouble() * 360) - 180 : random.Next(-18, 19) * 10;

        static (GeoGeometry, GeoBounds)[] CreateRowGroup(Random random)
        {
            var center = CreateLongitude(random);
            return [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ =>
            {
                var latitude = random.Next(-9, 10) * 10;
                var west = Math.Clamp(center + (random.NextDouble() * 20) - 10, -180, 180);
                if (random.Next(6) is 0)
                {
                    // Across the 180th meridian, with a bbox of less than 180 degrees
                    var (start, end) = (180 - random.Next(1, 90), -180 + random.Next(1, 90));
                    return ((GeoGeometry)new GeoMultiPoint([new(start, latitude), new(180, latitude), new(-180, latitude), new(end, latitude)]), new GeoBounds(start, latitude, end, latitude));
                }

                var east = Math.Min(180, west + (random.Next(3) * 5));
                return (new GeoLineString([new(west, latitude), new(east, latitude)]), new GeoBounds(west, latitude, east, latitude));
            })];
        }
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("planar", 0)]
    [InlineData("spherical", 1)]
    [InlineData("SPHERICAL", 1)]
    public async Task ReadAsync_Bounds_LineThatBendsTowardThePole(string? edges, int expectedCount)
    {
        // The great-circle arc goes up to the latitude 67.79, at the longitude 0
        var data = CreateFileWithEdges(edges, ParquetFileBuilder.Line(new(-45, 60), new(45, 60)));
        Assert.HasCount(expectedCount, await ReadWithBounds(data, new GeoBounds(-1, 66, 1, 70)));
        Assert.Empty(await ReadWithBounds(data, new GeoBounds(-1, 68, 1, 70)));
        Assert.Single(await ReadWithBounds(data, new GeoBounds(-46, 59, -44, 61)));
    }

    [Theory]
    [InlineData(null, 0, 1)]
    [InlineData("planar", 0, 1)]
    [InlineData("spherical", 1, 0)]
    public async Task ReadAsync_Bounds_EdgeAcrossTheAntimeridian(string? edges, int expectedCountAtAntimeridian, int expectedCountAtGreenwich)
    {
        var data = CreateFileWithEdges(edges, ParquetFileBuilder.Line(new(179, 0), new(-179, 0)));
        Assert.HasCount(expectedCountAtAntimeridian, await ReadWithBounds(data, new GeoBounds(179.4, -1, -179.4, 1)));
        Assert.HasCount(expectedCountAtGreenwich, await ReadWithBounds(data, new GeoBounds(-1, -1, 1, 1)));
    }

    [Theory]
    [InlineData("\"geodesic\"")]
    [InlineData("\"\"")]
    [InlineData("\"\\uD800\"")]
    [InlineData("null")]
    [InlineData("1")]
    public async Task ReadAsync_UnknownEdges_ThrowsFormatExceptionWithBoundsOnly(string edges)
    {
        var data = CreateFileWithJsonEdges(edges, ParquetFileBuilder.Point(1, 2));
        using var stream = new MemoryStream(data);
        Assert.Single(await GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<FormatException>(() => ReadWithBounds(data, new GeoBounds(0, 0, 10, 10)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadAsync_Bounds_SphericalEdgesWithCovering(bool withStatistics)
    {
        var data = ParquetFileBuilder.SphericalEdges(withStatistics);
        await AssertIds(new GeoBounds(-1, 66, 1, 70), 0);
        await AssertIds(new GeoBounds(179.4, -1, 179.6, 1), 1);
        await AssertIds(new GeoBounds(-1, -1, 1, 1));

        async Task AssertIds(GeoBounds bounds, params int[] expected) => Assert.Equal(expected, (await ReadWithBounds(data, bounds)).Select(feature => (int)feature.Properties["id"]!));
    }

    [Fact]
    public async Task ReadAsync_Bounds_EdgesOfAnotherGeometryColumn_AreIgnored()
    {
        var geo = ParquetFileBuilder.GeoWithTwoGeometries.Replace("\"other_geometry\":{", "\"other_geometry\":{\"edges\":\"spherical\",", StringComparison.Ordinal);
        var line = ParquetFileBuilder.Line(new(-45, 60), new(45, 60));
        var data = new ParquetFileBuilder(geo).AddRowGroup(1, ParquetFileBuilder.Geometry(line), ParquetFileBuilder.Geometry(line) with { Path = "other_geometry" }).Build();
        var bounds = new GeoBounds(-1, 66, 1, 70);
        Assert.Empty(await ReadWithBounds(data, bounds));

        using var stream = new MemoryStream(data);
        Assert.Single(await GeoParquet.ReadAsync(stream, new GeoParquetReaderOptions { Bounds = bounds, GeometryColumn = "other_geometry" }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAsync_Bounds_SphericalEdgesOutOfTheGlobe_UsePlanarBounds()
    {
        // Projected coordinates, and positions that are not finite: there is no great-circle arc between them
        var projected = ParquetFileBuilder.Line(new(500_000, 4_600_000), new(500_100, 4_600_100));
        foreach (var geometry in new[] { projected, ParquetFileBuilder.Line(new(double.NaN, 0), new(3, 4)), ParquetFileBuilder.Line(new(double.NegativeInfinity, 0), new(3, 4)), ParquetFileBuilder.Line(new(0, double.NaN), new(3, 4)) })
        {
            foreach (var bounds in new GeoBounds[] { new(500_050, 4_600_050, 500_060, 4_600_060), new(-180, -90, 180, 90), new(-10, -10, 10, 10), new(100, 0, 110, 1) })
            {
                var expected = await ReadWithBounds(CreateFileWithEdges("planar", geometry), bounds);
                var actual = await ReadWithBounds(CreateFileWithEdges("spherical", geometry), bounds);
                Assert.HasCount(expected.Count, actual);
            }
        }

        Assert.Single(await ReadWithBounds(CreateFileWithEdges("spherical", projected), new GeoBounds(500_050, 4_600_050, 500_060, 4_600_060)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadFeaturesAsync_Covering_SkipsTheRowGroups(bool isFloat)
    {
        var rowGroups = Enumerable.Range(0, 100).Select(i => new[] { ((GeoGeometry)new GeoLineString(Enumerable.Range(0, 100).Select(j => new GeoPosition(i + (j / 200d), 1.1))), new GeoBounds(i, 1.1, i + 0.495, 1.1)) }).ToArray();
        var data = ParquetFileBuilder.WithCovering(rowGroups, isFloat, withStatistics: true);
        using var stream = new CountingStream(data);
        var features = await GeoParquet.ReadFeaturesAsync(stream, new GeoParquetReaderOptions { Bounds = new GeoBounds(42.1, 1, 42.2, 2) }, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(42, Assert.Single(features).Properties["id"]);
        Assert.True(stream.BytesRead < GetMetadataLength(data) + ((data.Length - GetMetadataLength(data)) / 50), $"{stream.BytesRead} bytes read out of {data.Length}");
    }

    [Theory]
    [InlineData("uncompressed-v1")]
    [InlineData("snappy-v2")]
    [InlineData("plain-v1")]
    [InlineData("delta-v2")]
    [InlineData("split-v1")]
    [InlineData("pages-v1")]
    public async Task ReadAsync_Bounds_SkipsValuesOfEveryEncoding(string name)
    {
        var data = File.ReadAllBytes(GetPath($"generated/{name}.parquet"));
        foreach (var bounds in new GeoBounds[] { new(20, -30, 40, 30), new(100, -50, 100.5, 80), new(148, 74, 149, 75), new(-300, 0, -290, 1) })
        {
            await AssertReadWithBounds(data, bounds, minimumCount: 1);
        }
    }

    [Fact]
    public async Task ReadAsync_BoundsWithoutMatch_ReadsNoProperty()
    {
        // The only page of the property is not valid
        var data = ParquetFileBuilder.WithValues(2, new ParquetFileBuilder.Column("value", ParquetFileBuilder.Int32, new byte[1000]) { UncompressedLength = 1 });
        using var stream = new CountingStream(data);
        Assert.Empty(await GeoParquet.ReadAsync(stream, new GeoParquetReaderOptions { Bounds = new GeoBounds(10, 10, 20, 20) }, TestContext.Current.CancellationToken));
        Assert.True(stream.BytesRead < data.Length - 1000, $"{stream.BytesRead} bytes read out of {data.Length}");

        using var stream2 = new MemoryStream(data);
        await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(stream2, new GeoParquetReaderOptions { Bounds = new GeoBounds(1, 1, 20, 20) }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadFeaturesAsync_RowGroupOfManyNulls_AllocatesLittle()
    {
        var (features, allocated) = await ReadFirstFeatures(ParquetFileBuilder.NullRows(1_000_000_000), count: 1000);
        Assert.HasCount(1000, features);
        Assert.All(features, feature => Assert.Null(feature.Geometry));
        Assert.All(features, feature => Assert.Empty(feature.Properties));
        Assert.True(allocated < 5_000_000, $"{allocated} bytes allocated");
    }

    [Theory]
    [InlineData(1_000_000_000)]
    [InlineData(int.MaxValue)]
    public async Task ReadFeaturesAsync_FewerValuesThanRows_ThrowsFormatException(int rowCount)
    {
        var data = ParquetFileBuilder.MissingRows(rowCount);
        var before = GC.GetTotalAllocatedBytes(precise: true);
        using var stream = new MemoryStream(data);
        var exception = await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("The column chunk of 'geometry' has fewer values than its row group.", exception.Message);
        Assert.True(GC.GetTotalAllocatedBytes(precise: true) - before < 100_000_000);
    }

    [Fact]
    public async Task ReadAsync_ValueCountIsNotRowCount_ThrowsFormatException()
    {
        var data = ParquetFileBuilder.WithValues(2, new ParquetFileBuilder.Column("value", ParquetFileBuilder.Int32, new byte[8]) { ValueCount = 3 });
        using var stream = new MemoryStream(data);
        var exception = await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("The column chunk of 'value' does not have as many values as its row group has rows.", exception.Message);
    }

    [Fact]
    public async Task ReadAsync_NullsOfWideType_AllocatesLittle()
    {
        var (features, allocated) = await ReadFirstFeatures(ParquetFileBuilder.WideByteStreamSplitNulls(), count: 10);
        Assert.HasCount(3, features);
        Assert.All(features, feature => Assert.Empty(feature.Properties));
        Assert.True(allocated < 5_000_000, $"{allocated} bytes allocated");
    }

    [Fact]
    public async Task ReadFeaturesAsync_LargeDictionaryValue_IsCopiedPerFeature()
    {
        var (features, allocated) = await ReadFirstFeatures(ParquetFileBuilder.LargeDictionaryValue(valueLength: 1_000_000, rowCount: 4_000), count: 2);
        var values = features.Select(feature => Assert.IsType<byte[]>(feature.Properties["value"])).ToArray();
        Assert.Equal([1_000_000, 1_000_000], values.Select(value => value.Length));
        Assert.NotSame(values[0], values[1]);
        Assert.True(allocated < 20_000_000, $"{allocated} bytes allocated");

        // The geometries cannot be changed, so the features share the one of the dictionary
        Assert.Same(features[0].Geometry, features[1].Geometry);
    }

    [Fact]
    public async Task ReadFeaturesAsync_Bounds_MeasuresADictionaryGeometryOnce()
    {
        // The rows cost nothing next to the points of the line, so 100 times more of them do not take 100 times longer
        var reference = await Measure(rowCount: 200);
        var elapsed = await Measure(rowCount: 20_000);
        Assert.True(elapsed < (10 * reference) + TimeSpan.FromMilliseconds(50), $"{elapsed} for 20,000 rows, {reference} for 200 rows");

        using var stream = new MemoryStream(ParquetFileBuilder.LargeDictionaryGeometry(pointCount: 10, rowCount: 3));
        var features = await GeoParquet.ReadAsync(stream, new GeoParquetReaderOptions { Bounds = new GeoBounds(1, 1, 2, 2) }, TestContext.Current.CancellationToken);
        Assert.HasCount(3, features);
        Assert.Same(features[0].Geometry, features[2].Geometry);

        // The stream completes synchronously, on this thread
        static async Task<TimeSpan> Measure(int rowCount)
        {
            using var stream = new MemoryStream(ParquetFileBuilder.LargeDictionaryGeometry(pointCount: 100_000, rowCount));
            var stopwatch = ThreadCpuStopwatch.StartNew();
            Assert.Empty(await GeoParquet.ReadAsync(stream, new GeoParquetReaderOptions { Bounds = new GeoBounds(10, 10, 20, 20) }, TestContext.Current.CancellationToken));
            return stopwatch.Elapsed;
        }
    }

    [Fact]
    public async Task ReadAsync_DictionaryOfBooleans_AllocatesLittle()
    {
        var data = ParquetFileBuilder.BooleanDictionary(length: 1_000_000);
        var (features, allocated) = await ReadFirstFeatures(data, count: 3);
        Assert.Equal([false, true, true], features.Select(feature => Assert.IsType<bool>(feature.Properties["value"])));
        Assert.True(allocated < 5_000_000, $"{allocated} bytes allocated");
    }

    [Fact]
    public async Task ReadFeaturesAsync_LargeDeltaPrefix_DecodesOneValueAtATime()
    {
        var (features, allocated) = await ReadFirstFeatures(ParquetFileBuilder.LargeDeltaPrefix(valueLength: 100_000, rowCount: 4_000), count: 200);
        Assert.HasCount(200, features);
        Assert.All(features, feature => Assert.HasCount(100_000, Assert.IsType<byte[]>(feature.Properties["value"])));
        Assert.True(allocated < 30_000_000, $"{allocated} bytes allocated");
    }

    [Fact]
    public async Task ReadAsync_PageV2OfNulls_EveryCodec()
    {
        foreach (var codec in ParquetFileBuilder.Codecs)
        {
            using var stream = new MemoryStream(ParquetFileBuilder.NullPage(codec));
            var features = await GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
            Assert.HasCount(3, features);
            Assert.All(features, feature => Assert.Empty(feature.Properties));
        }
    }

    [Fact]
    public async Task ReadAsync_OverlappingColumnChunks_ThrowsFormatException()
    {
        using var stream = new MemoryStream(ParquetFileBuilder.OverlappingColumnChunks());
        var exception = await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("Two column chunks of the Parquet file overlap.", exception.Message);
    }

    [Fact]
    public void ColumnReaders_LimitTheDecompressedPagesTheyHoldTogether()
    {
        // A page of 2 INT32 values (12 bytes with its header), compressed with Snappy: its length (8), then a literal of 8 bytes
        byte[] page = [0x15, 0x00, 0x15, 0x10, 0x15, 0x14, 0x2C, 0x15, 0x04, 0x15, 0x00, 0x15, 0x06, 0x15, 0x06, 0x00, 0x00, 8, 7 << 2, 1, 0, 0, 0, 2, 0, 0, 0];
        var column = new ParquetColumn(["value"], new ParquetMetadata.SchemaElement { Name = "value", Type = ParquetColumn.Int32 }, maxDefinitionLevel: 0, maxRepetitionLevel: 0);
        var budget = new ParquetPageBudget(16);
        var readers = Enumerable.Range(0, 3).Select(_ => new ParquetColumnReader([.. page, .. page], column, ParquetCompression.Snappy, rowCount: 4, budget)).ToArray();
        Assert.Equal(1, Read(0));
        Assert.Equal(1, Read(1));
        Assert.Throws<NotSupportedException>(() => Read(2));

        // The page of the first column is released after its last row, not when the next one is read
        Assert.Equal(2, Read(0));
        readers[2] = new ParquetColumnReader([.. page, .. page], column, ParquetCompression.Snappy, rowCount: 4, budget);
        readers[2].Skip(1, TestContext.Current.CancellationToken);
        Assert.Equal(2, Read(2));
        Assert.Equal(1, Read(0));

        // A page whose rows are all skipped is not decompressed
        readers[2].Skip(2, TestContext.Current.CancellationToken);

        object? Read(int index) => readers[index].Read(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReadFeaturesAsync_CanceledInARowGroup()
    {
        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var count = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            await foreach (var feature in GeoParquet.ReadFeaturesAsync(GetPath("generated/plain-v1.parquet"), cancellationToken: cancellationTokenSource.Token))
            {
                count++;
                await cancellationTokenSource.CancelAsync();
            }
        });
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData("0.3", 30)]
    [InlineData("1.5", 29)]
    [InlineData("-1.5", 29)]
    [InlineData("0", 30)]
    [InlineData("0.1", 37)]
    [InlineData("123456789.123456789", 29)]
    public async Task ReadAsync_DecimalBeyond28Digits_IsTheNearestDouble(string value, int scale)
    {
        var separator = value.IndexOf('.', StringComparison.Ordinal);
        var digits = separator < 0 ? 0 : value.Length - separator - 1;
        var unscaled = BigInteger.Parse(value.Replace(".", "", StringComparison.Ordinal), CultureInfo.InvariantCulture) * BigInteger.Pow(10, scale - digits);
        var actual = Assert.Single(await ReadValues(CreateDecimal(unscaled.ToByteArray(isBigEndian: true), scale)));
        Assert.Equal(double.Parse(value, CultureInfo.InvariantCulture), Assert.IsType<double>(actual));
    }

    [Fact]
    public async Task ReadAsync_DecimalOfManyDigits_ThrowsFormatException()
    {
        using var stream = new MemoryStream(CreateDecimal([1, .. new byte[1_000_000]], scale: 30));
        await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0, 0L)]
    [InlineData(86_399_999_999, 863_999_999_990)]
    [InlineData(86_400_000_000, null)]
    [InlineData(-1, null)]
    [InlineData(1844674407370955261, null)]
    [InlineData(long.MinValue, null)]
    [InlineData(long.MaxValue, null)]
    public Task ReadAsync_TimeMicros(long value, long? expectedTicks) => AssertTime(ParquetFileBuilder.TimeMicrosType, value, expectedTicks);

    [Theory]
    [InlineData(199, 1L)]
    [InlineData(-1, null)]
    [InlineData(long.MaxValue, null)]
    public Task ReadAsync_TimeNanos(long value, long? expectedTicks) => AssertTime(ParquetFileBuilder.TimeNanosType, value, expectedTicks);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadAsync_EncryptedColumn_ThrowsNotSupportedException(bool hasMetadata)
    {
        using var stream = new MemoryStream(ParquetFileBuilder.EncryptedColumn(hasMetadata));
        var exception = await Assert.ThrowsAsync<NotSupportedException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("The column 'value' of the Parquet file is encrypted, which is not supported.", exception.Message);
    }

    [Theory]
    [InlineData(0x7FFFFFC8L)]
    [InlineData(5_000_000_000L)]
    public async Task ReadAsync_ColumnChunkLargerThanAnArray_ThrowsNotSupportedException(long chunkLength)
    {
        var data = ParquetFileBuilder.WithValues(1, new ParquetFileBuilder.Column("value", ParquetFileBuilder.Int32, [1, 0, 0, 0]) { ChunkLength = chunkLength });
        using var stream = new SparseStream(data, data.Length - GetMetadataLength(data), chunkLength);
        var exception = await Assert.ThrowsAsync<NotSupportedException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("The column chunk of 'value' has " + chunkLength.ToString(CultureInfo.InvariantCulture) + " bytes", exception.Message);
    }

    [Theory]
    [InlineData(null, 1d)]
    [InlineData("other_geometry", 3d)]
    public async Task ReadAsync_SeveralGeometryColumns_AreNotProperties(string? geometryColumn, double longitude)
    {
        using var stream = new MemoryStream(ParquetFileBuilder.TwoGeometries());
        var features = await GeoParquet.ReadAsync(stream, new GeoParquetReaderOptions { GeometryColumn = geometryColumn }, TestContext.Current.CancellationToken);
        var feature = Assert.Single(features);
        Assert.Equal(longitude, Assert.IsType<GeoPoint>(feature.Geometry).GetPositions().Single().Longitude);
        Assert.Equal("value", Assert.Single(feature.Properties).Key);
    }

    [Fact]
    public async Task ReadAsync_InvalidLeadingMagicNumber_ThrowsFormatException()
    {
        var data = File.ReadAllBytes(GetPath("example.parquet"));
        for (var i = 0; i < 4; i++)
        {
            var corrupted = (byte[])data.Clone();
            corrupted[i] = 0;
            using var stream = new MemoryStream(corrupted);
            await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
        }

        // The file starts at the position of the stream
        using var prefixed = new MemoryStream([1, 2, 3, .. data]);
        prefixed.Position = 3;
        Assert.HasCount(5, await GeoParquet.ReadAsync(prefixed, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAsync_InvalidSurrogateInGeoMetadata_ThrowsFormatException()
    {
        var geo = ParquetFileBuilder.GeoWithTwoGeometries.Replace("other_geometry", "\\uD800", StringComparison.Ordinal);
        using var stream = new MemoryStream(new ParquetFileBuilder(geo).AddRowGroup(1, ParquetFileBuilder.Geometry(ParquetFileBuilder.Point(1, 2))).Build());
        await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAsync_Float16()
    {
        ushort[] bits = [0x3800, 0xC100, 0x0000, 0x8000, 0x0001, 0x7BFF, 0x7C00, 0xFC00, 0x7E00];
        var values = await ReadValues(ParquetFileBuilder.Float16(bits));
        Assert.Equal(bits, values.Select(value => BitConverter.HalfToUInt16Bits(Assert.IsType<Half>(value))));
        Assert.Equal((Half)0.5, values[0]);
        Assert.Equal((Half)(-2.5), values[1]);
    }

    [Fact]
    public async Task ReadAsync_TimestampNanos_RoundsDown()
    {
        var values = await ReadValues(ParquetFileBuilder.TimestampNanos([-101, -100, -99, -1, 0, 1, 99, 100, long.MinValue, long.MaxValue]));
        Assert.All(values, value => Assert.Equal(DateTimeKind.Utc, Assert.IsType<DateTime>(value).Kind));
        Assert.Equal([-2, -1, -1, -1, 0, 0, 0, 1, -92_233_720_368_547_759, 92_233_720_368_547_758], values.Select(value => ((DateTime)value! - DateTime.UnixEpoch).Ticks));
    }

    [Fact]
    public async Task ReadAsync_ZeroBitDictionaryIndexes()
    {
        Assert.Equal(Enumerable.Repeat((object?)42, 8), await ReadValues(ParquetFileBuilder.ZeroBitDictionary()));
    }

    [Fact]
    public async Task ReadAsync_Lz4HadoopBlockOfSeveralChunks()
    {
        var values = await ReadValues(ParquetFileBuilder.Lz4HadoopChunks());
        Assert.Equal(["ABCD", "EFGH"], values.Select(value => Encoding.ASCII.GetString(Assert.IsType<byte[]>(value))));
    }

    [Fact]
    public async Task ReadAsync_NullableColumn_SeveralPages()
    {
        var (file, values) = ParquetFileBuilder.NullablePages();
        using var stream = new MemoryStream(file);
        var features = await GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(values, features.Select(feature => (int?)feature.Properties.GetValueOrDefault("value")));

        // The geometry column is required
        Assert.Equal(Enumerable.Range(0, values.Length).Select(i => new GeoPosition(i, i)), features.Select(feature => Assert.IsType<GeoPoint>(feature.Geometry).Position));
    }

    [Fact]
    public async Task ReadAsync_UncompressedPageOfCompressedColumn()
    {
        Assert.Equal([1, 2, 3, 4], await ReadValues(ParquetFileBuilder.UncompressedPageOfCompressedColumn()));
    }

    [Fact]
    public async Task ReadAsync_UncompressedPageWithInvalidLength_ThrowsFormatException()
    {
        var column = new ParquetFileBuilder.Column("value", ParquetFileBuilder.Int32, [1, 0, 0, 0]) { UncompressedLength = 8 };
        using var stream = new MemoryStream(new ParquetFileBuilder(ParquetFileBuilder.Geo).AddRowGroup(1, ParquetFileBuilder.Geometry(ParquetFileBuilder.Point(1, 2)), column).Build());
        var exception = await Assert.ThrowsAsync<FormatException>(() => GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("The size of an uncompressed page of the Parquet file does not match its header.", exception.Message);
    }

    [Fact]
    public async Task ReadAsync_NotFinitePoints_GiveNoGeometry()
    {
        using var stream = new MemoryStream(ParquetFileBuilder.NotFinitePoints());
        var features = await GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.HasCount(7, features);
        Assert.All(features.Take(5), feature => Assert.Null(feature.Geometry));
        Assert.Equal(new GeoPosition(1, 2), Assert.IsType<GeoPoint>(features[5].Geometry).Position);
        Assert.Equal([new GeoPosition(double.NaN, 0), new(3, 4)], Assert.IsType<GeoLineString>(features[6].Geometry).Positions);
    }

    private static byte[] CreateFileWithEdges(string? edges, byte[] wkb) => CreateFileWithJsonEdges(edges is null ? null : $"\"{edges}\"", wkb);

    private static byte[] CreateFileWithJsonEdges(string? edges, byte[] wkb)
    {
        var geo = edges is null ? ParquetFileBuilder.Geo : ParquetFileBuilder.Geo.Replace("\"encoding\"", $"\"edges\":{edges},\"encoding\"", StringComparison.Ordinal);
        return new ParquetFileBuilder(geo).AddRowGroup(1, ParquetFileBuilder.Geometry(wkb)).Build();
    }

    private static async Task<GeoFeatureCollection> ReadWithBounds(byte[] data, GeoBounds bounds)
    {
        using var stream = new MemoryStream(data);
        return await GeoParquet.ReadAsync(stream, new GeoParquetReaderOptions { Bounds = bounds }, TestContext.Current.CancellationToken);
    }

    // A read with a box returns the features of a read of the whole file whose bounds intersect it
    private static async Task AssertReadWithBounds(byte[] data, GeoBounds bounds, int minimumCount, GeoEdgeType edgeType = GeoEdgeType.Planar)
    {
        using var stream = new MemoryStream(data);
        var all = await GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
        var expected = all.Where(feature => feature.Geometry?.GetBounds(edgeType) is { } featureBounds && bounds.Intersects(featureBounds)).ToList();
        using var boundedStream = new MemoryStream(data);
        var actual = await GeoParquet.ReadAsync(boundedStream, new GeoParquetReaderOptions { Bounds = bounds }, TestContext.Current.CancellationToken);
        Assert.HasCountGreaterThanOrEqual(minimumCount, expected);
        Assert.Equal(GeoJson.Format(new GeoFeatureCollection(expected)), GeoJson.Format(actual), message: bounds.ToString());
    }

    // The first features of a file, and the bytes allocated to read them. The stream completes synchronously, on this thread.
    private static async Task<(List<GeoFeature> Features, long AllocatedBytes)> ReadFirstFeatures(byte[] data, int count)
    {
        using var stream = new MemoryStream(data);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var features = await GeoParquet.ReadFeaturesAsync(stream, cancellationToken: TestContext.Current.CancellationToken).Take(count).ToListAsync(TestContext.Current.CancellationToken);
        return (features, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static byte[] CreateDecimal(byte[] unscaled, int scale)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, unscaled.Length);
        return ParquetFileBuilder.WithValues(1, new ParquetFileBuilder.Column("value", ParquetFileBuilder.ByteArray, [.. length, .. unscaled]) { LogicalType = ParquetFileBuilder.DecimalType(scale, 38) });
    }

    private static async Task AssertTime(byte[] logicalType, long value, long? expectedTicks)
    {
        var page = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(page, value);
        var data = ParquetFileBuilder.WithValues(1, new ParquetFileBuilder.Column("value", ParquetFileBuilder.Int64, page) { LogicalType = logicalType });
        if (expectedTicks is { } ticks)
        {
            Assert.Equal(new TimeOnly(ticks), Assert.Single(await ReadValues(data)));
        }
        else
        {
            var exception = await Assert.ThrowsAsync<FormatException>(() => ReadValues(data));
            Assert.Equal("A time of the Parquet file is out of range.", exception.Message);
        }
    }

    private static async Task<List<object?>> ReadValues(byte[] file)
    {
        using var stream = new MemoryStream(file);
        var features = await GeoParquet.ReadAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
        return [.. features.Select(feature => feature.Properties["value"])];
    }

    [Fact]
    public async Task Documentation_ReadFeaturesAsync()
    {
        #region GeoGeoParquet_ReadFeaturesAsync
        // The file is read one row group at a time; with a box, the row groups outside of it are skipped when the file
        // has a bbox covering column
        var northAmerica = new GeoBounds(West: -130, South: 25, East: -60, North: 60);
        var names = new List<string?>();
        await foreach (var country in GeoParquet.ReadFeaturesAsync("TestData/example.parquet", new GeoParquetReaderOptions { Bounds = northAmerica }))
        {
            names.Add((string?)country.Properties["name"]);
        }

        Assert.Equal(["Canada", "United States of America"], names);
        #endregion
    }

    [Fact]
    public async Task Documentation_ReadAsync()
    {
        #region GeoGeoParquet_ReadAsync
        var countries = await GeoParquet.ReadAsync("TestData/example.parquet");
        var canada = countries.First(country => (string?)country.Properties["name"] is "Canada");
        Assert.Equal("North America", canada.Properties["continent"]);

        // Write the features in another format, such as FlatGeobuf
        var flatGeobuf = FlatGeobuf.Write(countries);
        #endregion

        Assert.NotEmpty(flatGeobuf);
    }

    // The metadata at the end of the file, with its length and the "PAR1" signature, which the reader reads first
    private static int GetMetadataLength(byte[] data) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(data.Length - 8)) + 8;

    private static void AssertValue(string expected, object? actual, string message)
    {
        switch (actual)
        {
            case float value:
                Assert.Equal(double.Parse(expected, CultureInfo.InvariantCulture), value, message);
                break;
            case double value:
                Assert.Equal(double.Parse(expected, CultureInfo.InvariantCulture), value, message);
                break;
            case decimal value:
                Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), value, message);
                break;
            case bool value:
                Assert.Equal(expected, value ? "true" : "false", message);
                break;
            case byte[] value:
                Assert.Equal(expected, Convert.ToHexStringLower(value), message);
                break;
            case DateTime value:
                Assert.Equal(expected, value.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture), message);
                break;
            case DateOnly value:
                Assert.Equal(expected, value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), message);
                break;
            case TimeOnly value:
                Assert.Equal(expected, value.ToString(value.Ticks % TimeSpan.TicksPerSecond is 0 ? "HH:mm:ss" : "HH:mm:ss.ffffff", CultureInfo.InvariantCulture), message);
                break;
            default:
                Assert.Equal(expected, Convert.ToString(actual, CultureInfo.InvariantCulture), message);
                break;
        }
    }
}
