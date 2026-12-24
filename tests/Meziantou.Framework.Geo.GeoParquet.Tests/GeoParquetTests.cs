using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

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
