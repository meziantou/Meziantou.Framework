using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Meziantou.Framework.Geo;
using Meziantou.Framework.Geo.Maps;
using Meziantou.Framework.Geo.Maps.GeoPackage;
using Microsoft.Data.Sqlite;

namespace Meziantou.Framework.Geo.Maps.GeoPackage.Tests;

public sealed class GeoPackageMapFormatTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("geo-maps-gpkg-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void RoundTrip()
    {
        var format = GeoPackageMapFormat.Instance;
        var source = MapCatalog.Default.GetMap("Switzerland");
        var path = format.GetPath(_directory, source.Region);
        Assert.Equal(Path.Combine(_directory, "Switzerland.gpkg"), path);
        format.Write(path, source);

        Assert.True(format.TryGetRegion(path, out var region));
        Assert.Equal("Switzerland", region);
        var map = format.Open(path);
        Assert.Equal(source.Name, map.Name);
        Assert.Equal(source.Attribution, map.Attribution);
        Assert.Equal(source.Bounds, map.Bounds);
        Assert.Equal(source.Metadata.LastModified, map.Metadata.LastModified);
        Assert.Equal(source.Metadata.Sources, map.Metadata.Sources);
        Assert.Equal(source.Layers, map.Layers);
        foreach (var layer in source.Layers)
        {
            // FlatGeobuf orders the features along its index: the GeoPackage keeps the order it was given
            var expected = source.Load(layer);
            var actual = map.Load(layer);
            Assert.Equal(layer.ToString(), actual.Name);
            Assert.HasCount(expected.Count, actual);
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].Geometry!.GetPositions(), actual[i].Geometry!.GetPositions());
                Assert.Equal(expected[i].Properties.OrderBy(pair => pair.Key, StringComparer.Ordinal), actual[i].Properties.OrderBy(pair => pair.Key, StringComparer.Ordinal));
            }
        }

        var bern = map.Load(MapLayer.Cities).Single(city => city.Properties["name"] is "Bern");
        Assert.Equal(true, bern.Properties["capital"]);
        Assert.IsType<int>(bern.Properties["rank"]);
        Assert.IsType<long>(bern.Properties["population"]);
    }

    [Fact]
    public void LoadBounds()
    {
        var path = WriteSwitzerland();
        var map = GeoPackageMapFormat.Instance.Open(path);

        // The R-tree finds the candidates; the map keeps the features whose bounds intersect the box
        var cities = map.Load(MapLayer.Cities, new GeoBounds(West: 5.9, South: 46.1, East: 7.0, North: 46.6));
        Assert.Equal(["Geneva", "Lausanne"], cities.Select(city => (string)city.Properties["name"]!).Order(StringComparer.Ordinal));
        Assert.Empty(map.Load(MapLayer.Cities, new GeoBounds(0, 0, 1, 1)));
        Assert.HasCount(26, map.Load(MapLayer.StatesProvinces, map.Bounds!.Value));
    }

    [Fact]
    public void Load_BoundsCrossingAntimeridian()
    {
        var map = WriteAndOpen(new() { [MapLayer.Cities] = [CreateCity("Suva", 178.44, -18.14), CreateCity("Lomaloma", -178.98, -17.29), CreateCity("Meridian", 180, -16.8), CreateCity("Apia", -171.77, -13.83), CreateCity("Honiara", 159.95, -9.43)] });
        Assert.Equal(["Lomaloma", "Meridian", "Suva"], Load(new GeoBounds(177, -21, -178, -12)));

        // 180 and -180 are the same meridian
        Assert.Equal(["Lomaloma", "Meridian"], Load(new GeoBounds(-180, -21, -178, -12)));
        Assert.Equal(["Meridian", "Suva"], Load(new GeoBounds(177, -21, 180, -12)));
        Assert.Empty(Load(new GeoBounds(177, -8, -178, 0)));

        string[] Load(GeoBounds bounds) => [.. map.Load(MapLayer.Cities, bounds).Select(city => (string)city.Properties["name"]!).Order(StringComparer.Ordinal)];

        static GeoFeature CreateCity(string name, double longitude, double latitude) => new(new GeoPoint(new(longitude, latitude)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = name });
    }

    [Fact]
    public void Write_Failure()
    {
        // Nothing is left of a new map
        var path = GeoPackageMapFormat.Instance.GetPath(_directory, "Test");
        var layers = new Dictionary<MapLayer, GeoFeatureCollection>
        {
            [MapLayer.Borders] = [new GeoFeature(new GeoPoint(new(1, 1)))],
            [MapLayer.Cities] = [new GeoFeature(new GeoPoint(new(1, 1)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["fid"] = 1 })],
        };
        Assert.Throws<ArgumentException>("features", () => WriteAndOpen(layers));
        Assert.Empty(Directory.GetFileSystemEntries(_directory));

        // The previous map is not changed
        WriteAndOpen(new() { [MapLayer.Rivers] = [new GeoFeature(new GeoPoint(new(1, 1)))] });
        var expected = File.ReadAllBytes(path);
        Assert.Throws<ArgumentException>("features", () => WriteAndOpen(layers));
        Assert.Equal([path], Directory.GetFileSystemEntries(_directory));
        Assert.Equal(expected, File.ReadAllBytes(path));

        // Nor is it by an error in the middle of the file
        layers[MapLayer.Cities] = [new GeoFeature(new GeoPoint(new(1, 1)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = new InvalidValue() })];
        Assert.Throws<NotSupportedException>(() => WriteAndOpen(layers));
        Assert.Equal([path], Directory.GetFileSystemEntries(_directory));
        Assert.Equal(expected, File.ReadAllBytes(path));
    }

    [Fact]
    public void Write_DeletesJournalsOfPreviousFile()
    {
        var path = GeoPackageMapFormat.Instance.GetPath(_directory, "Test");
        File.WriteAllText(path + "-wal", "");
        File.WriteAllText(path + "-journal", "");
        File.SetAttributes(path + "-wal", FileAttributes.ReadOnly);
        WriteAndOpen(new() { [MapLayer.Rivers] = [new GeoFeature(new GeoPoint(new(1, 1)))] });
        Assert.Equal([path], Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public void Write_Failure_KeepsJournalsOfPreviousFile()
    {
        // Windows does not move a file that is open without FileShare.Delete
        if (!OperatingSystem.IsWindows())
            return;

        var layers = new Dictionary<MapLayer, GeoFeatureCollection> { [MapLayer.Rivers] = [new GeoFeature(new GeoPoint(new(1, 1)))] };
        var path = GeoPackageMapFormat.Instance.GetPath(_directory, "Test");
        WriteAndOpen(layers);
        var expected = File.ReadAllBytes(path);
        File.WriteAllText(path + "-journal", "journal");
        File.WriteAllText(path + "-wal", "wal");

        // The first journal is set aside, then the second one cannot be; then the journals can be, but not the file
        foreach (var locked in new[] { path + "-wal", path })
        {
            using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.ThrowsAny<Exception>(() => WriteAndOpen(layers));
            }

            Assert.Equal([path, path + "-journal", path + "-wal"], Directory.GetFileSystemEntries(_directory).Order(StringComparer.Ordinal));
            Assert.Equal(expected, File.ReadAllBytes(path));
            Assert.Equal("journal", File.ReadAllText(path + "-journal"));
            Assert.Equal("wal", File.ReadAllText(path + "-wal"));
        }
    }

    [Fact]
    public void Write_IsDeterministic()
    {
        var map = MapCatalog.Default.GetMap("Switzerland");
        var first = Path.Combine(_directory, "first", "Switzerland.gpkg");
        var second = Path.Combine(_directory, "second", "Switzerland.gpkg");
        GeoPackageMapFormat.Instance.Write(first, map);
        GeoPackageMapFormat.Instance.Write(second, map);
        Assert.NotNull(map.Metadata.LastModified);
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));

        // Writing again replaces the file
        GeoPackageMapFormat.Instance.Write(first, map.Metadata, new Dictionary<MapLayer, GeoFeatureCollection> { [MapLayer.Borders] = map.Load(MapLayer.Borders) });
        Assert.Equal([MapLayer.Borders], GeoPackageMapFormat.Instance.Open(first).Layers);
    }

    [Fact]
    public void Properties()
    {
        using var json = JsonDocument.Parse("""{"a":[1,2]}""");
        var date = new DateTimeOffset(2026, 11, 6, 12, 30, 15, 250, TimeSpan.FromHours(2));
        var features = new GeoFeatureCollection
        {
            new GeoFeature(new GeoPoint(new(1, 1)), new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["text"] = "a",
                ["boolean"] = true,
                ["int"] = 1,
                ["long"] = 5_000_000_000L,
                ["double"] = 1.5,
                ["nan"] = double.NaN,
                ["date"] = date,
                ["bytes"] = new byte[] { 1, 2, 3 },
                ["json"] = json.RootElement.GetProperty("a"),
                ["number"] = 1,
                ["mixed"] = 1,
                ["absent"] = null,
            }),
            new GeoFeature(new GeoPoint(new(2, 2)), new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["number"] = 2.5,
                ["mixed"] = "b",
            }),
        };
        var map = WriteAndOpen(new() { [MapLayer.Cities] = features });
        var cities = map.Load(MapLayer.Cities);
        var first = cities[0].Properties;
        Assert.Equal("a", first["text"]);
        Assert.Equal(true, first["boolean"]);
        Assert.Equal(1, first["int"]);
        Assert.Equal(5_000_000_000L, first["long"]);
        Assert.Equal(1.5, first["double"]);
        Assert.Equal(date, first["date"]);
        Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])first["bytes"]!);
        Assert.Equal("[1,2]", first["json"]);

        // A column of mixed values gets the type that holds them all: a double for numbers, else the text
        Assert.Equal(1.0, first["number"]);
        Assert.Equal(2.5, cities[1].Properties["number"]);
        Assert.Equal("1", first["mixed"]);
        Assert.Equal("b", cities[1].Properties["mixed"]);

        // A null value, or a property a feature does not have, is not there; SQLite stores NaN as NULL
        Assert.DoesNotContain("absent", first);
        Assert.DoesNotContain("nan", first);
        Assert.DoesNotContain("text", cities[1].Properties);
    }

    [Fact]
    public void Properties_DateOnly()
    {
        var date = new DateOnly(2026, 11, 6);
        var map = WriteAndOpen(new()
        {
            [MapLayer.Cities] =
            [
                new GeoFeature(new GeoPoint(new(1, 1)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["founded"] = date, ["mixed"] = date }),
                new GeoFeature(new GeoPoint(new(2, 2)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["founded"] = DateOnly.MinValue, ["mixed"] = "unknown" }),
            ],
        });
        var cities = map.Load(MapLayer.Cities);
        Assert.Equal(date, cities[0].Properties["founded"]);
        Assert.Equal(DateOnly.MinValue, cities[1].Properties["founded"]);
        Assert.Equal("2026-11-06", cities[0].Properties["mixed"]);
        Assert.Equal("DATE", ExecuteScalar("SELECT type FROM pragma_table_info('cities') WHERE name = 'founded'"));
        Assert.Equal("TEXT", ExecuteScalar("SELECT type FROM pragma_table_info('cities') WHERE name = 'mixed'"));
    }

    [Fact]
    public void Geometries_Dimensions()
    {
        var map = WriteAndOpen(new()
        {
            [MapLayer.Borders] = [new GeoFeature(new GeoPoint(new(1, 2)))],
            [MapLayer.Cities] = [new GeoFeature(new GeoPoint(new(1, 2, 300)))],
            [MapLayer.Rivers] = [new GeoFeature(new GeoPoint(new(1, 2))), new GeoFeature(new GeoPoint(new GeoPosition(1, 2) { Measure = 4 }))],
            [MapLayer.Lakes] = [new GeoFeature(new GeoPoint(new GeoPosition(1, 2, 300) { Measure = 4 }))],
        });
        Assert.Equal(4.0, Assert.Single(map.Load(MapLayer.Lakes)).Geometry!.GetPositions().Single().Measure);

        // 0 when the values are prohibited, 2 when they are optional
        Assert.Equal("borders 0 0, cities 2 0, lakes 2 2, rivers 0 2", ExecuteScalar("SELECT group_concat(item, ', ') FROM (SELECT table_name || ' ' || z || ' ' || m AS item FROM gpkg_geometry_columns ORDER BY table_name)"));
    }

    [Fact]
    public void Geometries()
    {
        var geometries = new GeoGeometry?[]
        {
            new GeoPoint(new(1, 2)),
            new GeoPoint(new(1, 2, 300)),
            new GeoLineString([new(0, 0), new(1, 1)]),
            new GeoPolygon([[new(0, 0), new(4, 0), new(4, 4), new(0, 0)]]),
            new GeoMultiPoint([new(0, 0), new(1, 1)]),
            new GeoMultiLineString([new GeoLineString([new(0, 0), new(1, 1)]), new GeoLineString([new(2, 2), new(3, 3)])]),
            new GeoMultiPolygon([new GeoPolygon([[new(0, 0), new(1, 0), new(1, 1), new(0, 0)]])]),
            new GeoGeometryCollection([new GeoPoint(new(5, 5)), new GeoLineString([new(0, 0), new(1, 1)])]),
            null,
        };
        var map = WriteAndOpen(new() { [MapLayer.Rivers] = [.. geometries.Select(geometry => new GeoFeature(geometry))] });
        var rivers = map.Load(MapLayer.Rivers);
        Assert.HasCount(geometries.Length, rivers);
        for (var i = 0; i < geometries.Length; i++)
        {
            Assert.Equal(geometries[i]?.Type, rivers[i].Geometry?.Type);
            Assert.Equal(geometries[i]?.GetPositions(), rivers[i].Geometry?.GetPositions());
        }

        // A feature without geometry is not in the R-tree, so a box never finds it
        Assert.HasCount(geometries.Length - 1, map.Load(MapLayer.Rivers, new GeoBounds(-10, -10, 10, 10)));
    }

    [Fact]
    public void Write_InvalidColumnNames()
    {
        foreach (var name in new[] { "fid", "GEOM" })
        {
            var features = new GeoFeatureCollection { new GeoFeature(new GeoPoint(new(1, 1)), new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = 1 }) };
            Assert.Throws<ArgumentException>("features", () => WriteAndOpen(new() { [MapLayer.Cities] = features }));
        }

        // SQLite ends the statement at U+0000, and stores the names in UTF-8
        foreach (var name in new[] { "a\0b", "\0", "a\ud800", "\udc00b" })
        {
            var features = new GeoFeatureCollection { new GeoFeature(new GeoPoint(new(1, 1)), new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = 1 }) };
            Assert.Throws<ArgumentException>("features", () => WriteAndOpen(new() { [MapLayer.Cities] = features }));
        }

        // SQLite compares the names of the columns without case
        var duplicate = new GeoFeatureCollection { new GeoFeature(new GeoPoint(new(1, 1)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "a", ["Name"] = "b" }) };
        Assert.Throws<ArgumentException>("features", () => WriteAndOpen(new() { [MapLayer.Cities] = duplicate }));
    }

    [Fact]
    public void Write_UnusualColumnNames()
    {
        foreach (var name in new[] { "", " ", "\"", "a\"\"b", "'", "\n", "\U0001F600", "$p0", "select" })
        {
            var map = WriteAndOpen(new() { [MapLayer.Cities] = [new GeoFeature(new GeoPoint(new(1, 1)), new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = 1 })] });
            Assert.Equal(1, Assert.Single(map.Load(MapLayer.Cities)).Properties[name]);
        }
    }

    [Fact]
    public void Write_PositionNotANumber()
    {
        foreach (var position in new GeoPosition[] { new(double.NaN, 1), new(1, double.NaN) })
        {
            var features = new GeoFeatureCollection { new GeoFeature(new GeoLineString([new(0, 0), position, new(2, 2)])) };
            Assert.Throws<ArgumentException>("features", () => WriteAndOpen(new() { [MapLayer.Rivers] = features }));
        }
    }

    [Fact]
    public void Write_ColumnCount()
    {
        var properties = Enumerable.Range(0, 1997).ToDictionary(i => "p" + i.ToString(CultureInfo.InvariantCulture), i => (object?)i, StringComparer.Ordinal);
        var map = WriteAndOpen(new() { [MapLayer.Cities] = [new GeoFeature(new GeoPoint(new(1, 1)), properties)] });
        Assert.Equal(1996, Assert.Single(map.Load(MapLayer.Cities)).Properties["p1996"]);
        Assert.Equal(1996, Assert.Single(map.Load(MapLayer.Cities, new GeoBounds(0, 0, 2, 2))).Properties["p1996"]);

        // The limit is on the properties of the layer, not of each feature
        var features = new GeoFeatureCollection { new GeoFeature(new GeoPoint(new(1, 1)), properties), new GeoFeature(new GeoPoint(new(1, 1)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["other"] = 1 }) };
        Assert.Throws<ArgumentException>("features", () => WriteAndOpen(new() { [MapLayer.Cities] = features }));
    }

    [Fact]
    public void Catalog_ExtensionCase()
    {
        WriteAndOpen(new() { [MapLayer.Cities] = [new GeoFeature(new GeoPoint(new(1, 1)))] });
        File.Move(Path.Combine(_directory, "Test.gpkg"), Path.Combine(_directory, "France.GPKG"));

        // The file system decides whether France.gpkg is this file: the region is listed only when it can be opened
        var catalog = new MapCatalog(_directory, [GeoPackageMapFormat.Instance]);
        var isCaseInsensitive = File.Exists(Path.Combine(_directory, "France.gpkg"));
        Assert.Equal(isCaseInsensitive ? ["France"] : [], catalog.Regions);
        Assert.Equal(isCaseInsensitive, catalog.Contains("France"));
        Assert.Equal(isCaseInsensitive, catalog.TryGetMap("France", out _));
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The statements are built from the names of the triggers of the test file")]
    public void Load_GeometryIsNotBlob()
    {
        var path = Path.Combine(_directory, "Region.gpkg");
        var features = new GeoFeatureCollection { new GeoFeature(new GeoPoint(new(1, 1))) };
        GeoPackageMapFormat.Instance.Write(path, new MapMetadata("Region"), new Dictionary<MapLayer, GeoFeatureCollection> { [MapLayer.Cities] = features });

        // A file of another tool can store any value in the geometry column; the triggers of the R-tree call functions of
        // GeoPackage that SQLite does not have
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT group_concat('DROP TRIGGER \"' || name || '\";', ' ') FROM sqlite_master WHERE type = 'trigger'";
            var dropTriggers = (string)command.ExecuteScalar()!;
            command.CommandText = dropTriggers + " UPDATE cities SET geom = 'POINT (1 1)'";
            command.ExecuteNonQuery();
        }

        var map = GeoPackageMapFormat.Instance.Open(path);
        Assert.Throws<FormatException>(() => map.Load(MapLayer.Cities));
    }

    [Fact]
    public void Open_UntrustedFile()
    {
        var path = Path.Combine(_directory, "Region.gpkg");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES(NULL, 'features'), ('cities', 'features'), ('rivers', 'features');
                CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('cities', 'geom'), ('rivers', 'geom');
                CREATE VIEW cities AS SELECT NULL AS geom, (WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c) SELECT count(*) FROM c) AS n;
                CREATE TABLE rivers(fid INTEGER PRIMARY KEY, geom BLOB, data BLOB); INSERT INTO rivers VALUES(1, NULL, zeroblob(100000000));
                """;
            command.ExecuteNonQuery();
        }

        var map = GeoPackageMapFormat.Instance.Open(path);
        Assert.Throws<FormatException>(() => map.Load(MapLayer.Cities)); // a view that never returns
        Assert.Throws<FormatException>(() => map.Load(MapLayer.Rivers)); // a value of 100 MB
    }

    [Fact]
    public void Open_ContentsReadFromView()
    {
        // The FTS5 table reads its rows from a view
        var path = Path.Combine(_directory, "Region.gpkg");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE VIEW v AS SELECT 1 AS id, 'cities' AS table_name, 'features' AS data_type;
                CREATE VIRTUAL TABLE gpkg_contents USING fts5(table_name, data_type, content='v', content_rowid='id');
                """;
            command.ExecuteNonQuery();
        }

        Assert.Throws<FormatException>(() => GeoPackageMapFormat.Instance.Open(path));
    }

    [Fact]
    public void Open_InvalidFile()
    {
        var path = Path.Combine(_directory, "Invalid.gpkg");
        File.WriteAllText(path, "This is not a GeoPackage file, nor a SQLite database.");
        Assert.True(GeoPackageMapFormat.Instance.TryGetRegion(path, out _));
        Assert.Throws<FormatException>(() => GeoPackageMapFormat.Instance.Open(path));

        Assert.False(GeoPackageMapFormat.Instance.TryGetRegion(Path.Combine(_directory, "Missing.gpkg"), out _));
        Assert.False(GeoPackageMapFormat.Instance.TryGetRegion(_directory, out _));
        Assert.Equal("GeoPackage", GeoPackageMapFormat.Instance.Name);
    }

    [Fact]
    public void Catalog()
    {
        #region GeoMapsGeoPackage_Catalog
        // Write the map of a region as a GeoPackage file, which QGIS and GDAL open, such as maps/Switzerland.gpkg
        var directory = Directory.CreateTempSubdirectory().FullName;
        var switzerland = MapCatalog.Default.GetMap("Switzerland");
        GeoPackageMapFormat.Instance.Write(GeoPackageMapFormat.Instance.GetPath(directory, switzerland.Region), switzerland);

        // A catalog reads the GeoPackage files when it has the format, here before the folder formats
        var catalog = new MapCatalog(directory, [GeoPackageMapFormat.Instance, .. MapCatalog.DefaultFormats]);
        Assert.Equal(["Switzerland"], catalog.Regions);

        var map = catalog.GetMap("Switzerland");
        Assert.HasCount(26, map.Load(MapLayer.StatesProvinces));
        #endregion

        // With a map of a region in two formats, the first format of the catalog wins
        MapFormat.FlatGeobuf.Write(MapFormat.FlatGeobuf.GetPath(directory, "Switzerland"), new MapMetadata("Switzerland") { Name = "Folder" }, new Dictionary<MapLayer, GeoFeatureCollection> { [MapLayer.Borders] = map.Load(MapLayer.Borders) });
        Assert.Equal("Switzerland", catalog.GetMap("Switzerland").Name);
        Assert.Equal("Folder", new MapCatalog(directory).GetMap("Switzerland").Name);
        Assert.Equal("Folder", new MapCatalog(directory, [.. MapCatalog.DefaultFormats, GeoPackageMapFormat.Instance]).GetMap("Switzerland").Name);
        Assert.Equal(["Switzerland"], catalog.Regions);
        Directory.Delete(directory, recursive: true);
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The queries are constants of the tests")]
    private object? ExecuteScalar(string query)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_directory, "Test.gpkg"), Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = query;
        return command.ExecuteScalar();
    }

    private string WriteSwitzerland()
    {
        var path = GeoPackageMapFormat.Instance.GetPath(_directory, "Switzerland");
        GeoPackageMapFormat.Instance.Write(path, MapCatalog.Default.GetMap("Switzerland"));
        return path;
    }

    private Map WriteAndOpen(Dictionary<MapLayer, GeoFeatureCollection> layers)
    {
        var path = GeoPackageMapFormat.Instance.GetPath(_directory, "Test");
        GeoPackageMapFormat.Instance.Write(path, new MapMetadata("Test") { LastModified = DateTimeOffset.UnixEpoch }, layers);
        return GeoPackageMapFormat.Instance.Open(path);
    }

    private sealed class InvalidValue
    {
        public override string ToString() => throw new NotSupportedException();
    }
}
