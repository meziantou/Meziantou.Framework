using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.Sqlite;

namespace Meziantou.Framework.Geo.Tests;

// TestData/places.gpkg was written by GDAL 3.10.3 (docker image ghcr.io/osgeo/gdal:alpine-small-3.10.3) from three GeoJSON files:
//   ogr2ogr -f GPKG places.gpkg cities.geojson -nln cities
//   ogr2ogr -f GPKG -update places.gpkg regions.geojson -nln regions
//   ogr2ogr -f GPKG -update places.gpkg lines.geojson -nln lines3d   (the "id" property became the FID column)
// then compacted with "sqlite3 places.gpkg VACUUM". The values the tests expect are the ones "ogrinfo -al" prints.
public sealed class GeoPackageTests
{
    private static string GetPath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    [Fact]
    public void GetTables()
    {
        Assert.Equal(["cities", "regions", "lines3d"], GeoPackage.GetTables(GetPath("places.gpkg")));
    }

    [Fact]
    public void Read_Points()
    {
        var cities = GeoPackage.Read(GetPath("places.gpkg"), "cities");
        Assert.Equal("cities", cities.Name);
        Assert.HasCount(4, cities);
        Assert.Equal(["1", "2", "3", "4"], cities.Select(city => city.Id));

        var paris = cities[0];
        Assert.Equal(new GeoPosition(2.3522, 48.8566), Assert.IsType<GeoPoint>(paris.Geometry).Position);
        Assert.Equal("Paris", paris.Properties["name"]);
        Assert.Equal(2102650, paris.Properties["population"]); // MEDIUMINT
        Assert.Equal(105.4, paris.Properties["area"]); // REAL
        Assert.Equal(true, paris.Properties["capital"]); // BOOLEAN
        Assert.Equal(new DateOnly(52, 1, 1), paris.Properties["founded"]); // DATE
        Assert.Equal(new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero), paris.Properties["updated"]); // DATETIME

        Assert.Equal("Zürich – 日本", cities[1].Properties["name"]);
        Assert.Equal(false, cities[1].Properties["capital"]);
        Assert.DoesNotContain("founded", cities[1].Properties);

        // A feature without geometry, and without the NULL values
        Assert.Null(cities[2].Geometry);
        Assert.Equal(["name"], cities[2].Properties.Keys);
    }

    [Fact]
    public void Read_PolygonsAndLines()
    {
        var regions = GeoPackage.Read(GetPath("places.gpkg"), "REGIONS");
        var square = Assert.IsType<GeoPolygon>(regions[0].Geometry);
        Assert.HasCount(2, square.Rings);
        Assert.False(square.Contains(new GeoPosition(5, 5)));
        Assert.True(square.Contains(new GeoPosition(1, 1)));
        Assert.HasCount(2, Assert.IsType<GeoMultiPolygon>(regions[1].Geometry).Polygons);

        var line = Assert.Single(GeoPackage.Read(GetPath("places.gpkg"), "lines3d"));
        Assert.Equal("1", line.Id);
        Assert.Empty(line.Properties);
        Assert.Equal([new GeoPosition(0, 0, 100), new GeoPosition(1, 1, 200)], Assert.IsType<GeoLineString>(line.Geometry).Positions);
    }

    [Fact]
    public void Read_Bounds()
    {
        var europe = new GeoBounds(West: -10, South: 35, East: 30, North: 60);
        var cities = GeoPackage.Read(GetPath("places.gpkg"), "cities", new GeoPackageReaderOptions { Bounds = europe });
        Assert.Equal(["Paris", "Zürich – 日本"], cities.Select(city => (string?)city.Properties["name"]));

        var regions = GeoPackage.Read(GetPath("places.gpkg"), "regions", new GeoPackageReaderOptions { Bounds = new GeoBounds(20.5, 20.5, 25, 25) });
        Assert.Equal("islands", Assert.Single(regions).Properties["name"]);
    }

    [Theory]
    [InlineData(120, -120)]
    [InlineData(-120, 120)]
    [InlineData(2, 1)]
    [InlineData(139, 180)]
    public void Read_Bounds_Antimeridian(double west, double east)
    {
        var bounds = new GeoBounds(west, -80, east, 80);
        var expected = GeoPackage.Read(GetPath("places.gpkg"), "cities").Where(city => city.Geometry?.GetBounds() is { } cityBounds && bounds.Intersects(cityBounds)).Select(city => city.Id);
        var actual = GeoPackage.Read(GetPath("places.gpkg"), "cities", new GeoPackageReaderOptions { Bounds = bounds }).Select(city => city.Id);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Read_Bounds_Antimeridian_WithAndWithoutIndex(bool indexed)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(connection, """
            CREATE TABLE gpkg_contents (table_name TEXT NOT NULL PRIMARY KEY, data_type TEXT NOT NULL);
            CREATE TABLE gpkg_geometry_columns (table_name TEXT NOT NULL, column_name TEXT NOT NULL);
            CREATE TABLE points (fid INTEGER PRIMARY KEY, geom BLOB);
            INSERT INTO gpkg_contents VALUES ('points', 'features');
            INSERT INTO gpkg_geometry_columns VALUES ('points', 'geom');
            """);
        double[] longitudes = [-180, -175, -165, 0, 165, 175, 180];
        foreach (var longitude in longitudes)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO points (geom) VALUES ($geom)";
            command.Parameters.AddWithValue("$geom", CreatePoint(longitude, 0));
            command.ExecuteNonQuery();
        }

        if (indexed)
        {
            Execute(connection, "CREATE VIRTUAL TABLE rtree_points_geom USING rtree(id, minx, maxx, miny, maxy);");
            for (var i = 0; i < longitudes.Length; i++)
            {
                Execute(connection, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"INSERT INTO rtree_points_geom VALUES ({i + 1}, {longitudes[i]}, {longitudes[i]}, 0, 0)"));
            }
        }

        await AssertLongitudes(new GeoBounds(170, -1, -170, 1), [-180, -175, 175, 180]);
        await AssertLongitudes(new GeoBounds(170, -1, 180, 1), [-180, 175, 180]);
        await AssertLongitudes(new GeoBounds(-180, -1, -170, 1), [-180, -175, 180]);
        await AssertLongitudes(new GeoBounds(-170, -1, 170, 1), [-165, 0, 165]);
        await AssertLongitudes(new GeoBounds(170, 1, -170, 2), []);

        async Task AssertLongitudes(GeoBounds bounds, double[] expected)
        {
            var options = new GeoPackageReaderOptions { Bounds = bounds };
            Assert.Equal(expected, GeoPackage.Read(connection, options: options).Select(feature => Assert.IsType<GeoPoint>(feature.Geometry).Position.Longitude));
            var streamed = await GeoPackage.ReadFeaturesAsync(connection, options: options, cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(expected, streamed.Select(feature => Assert.IsType<GeoPoint>(feature.Geometry).Position.Longitude));
        }
    }

    [Fact]
    public void Read_Invalid()
    {
        Assert.Throws<FormatException>(() => GeoPackage.Read(GetPath("places.gpkg")));
        Assert.Throws<ArgumentException>(() => GeoPackage.Read(GetPath("places.gpkg"), "roads"));
        Assert.Throws<FileNotFoundException>(() => GeoPackage.Read(GetPath("missing.gpkg")));

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".gpkg");
        try
        {
            File.WriteAllBytes(path, [1, 2, 3, 4]);
            Assert.Throws<FormatException>(() => GeoPackage.Read(path));
            Assert.Throws<FormatException>(() => GeoPackage.GetTables(path));
        }
        finally
        {
            File.Delete(path);
        }

        // A SQLite database that is not a GeoPackage, and a geometry that is not a GeoPackage geometry
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Assert.Throws<FormatException>(() => GeoPackage.Read(connection));
        Execute(connection, """
            CREATE TABLE gpkg_contents (table_name TEXT NOT NULL PRIMARY KEY, data_type TEXT NOT NULL);
            CREATE TABLE gpkg_geometry_columns (table_name TEXT NOT NULL, column_name TEXT NOT NULL);
            CREATE TABLE points (fid INTEGER PRIMARY KEY, geom BLOB);
            INSERT INTO gpkg_contents VALUES ('points', 'features');
            INSERT INTO gpkg_geometry_columns VALUES ('points', 'geom');
            INSERT INTO points VALUES (1, x'0102030405060708');
            """);
        Assert.Throws<FormatException>(() => GeoPackage.Read(connection));
    }

    [Fact]
    public async Task ReadFeaturesAsync_MatchesRead()
    {
        foreach (var table in GeoPackage.GetTables(GetPath("places.gpkg")))
        {
            var expected = GeoPackage.Read(GetPath("places.gpkg"), table);
            expected.Name = null;
            var features = await GeoPackage.ReadFeaturesAsync(GetPath("places.gpkg"), table, cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(GeoJson.Format(expected), GeoJson.Format(new GeoFeatureCollection(features)));
        }

        await Assert.ThrowsAsync<FormatException>(async () => await GeoPackage.ReadFeaturesAsync(GetPath("places.gpkg"), cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadFeaturesAsync_LargeTable_ReadsAsTheFeaturesAreEnumerated()
    {
        // A view of 1,000,000 rows generated by SQLite as they are read: each geometry is built by a function that counts the rows
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var generated = 0;
        connection.CreateFunction("make_point", (long i) =>
        {
            generated++;
            return CreatePoint(i % 360 - 180, 0);
        });
        Execute(connection, """
            CREATE TABLE gpkg_contents (table_name TEXT NOT NULL PRIMARY KEY, data_type TEXT NOT NULL);
            CREATE TABLE gpkg_geometry_columns (table_name TEXT NOT NULL, column_name TEXT NOT NULL);
            CREATE VIEW points AS WITH RECURSIVE r(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM r WHERE i < 999999) SELECT i AS n, make_point(i) AS geom FROM r;
            INSERT INTO gpkg_contents VALUES ('points', 'features');
            INSERT INTO gpkg_geometry_columns VALUES ('points', 'geom');
            """);

        var index = 0;
        await foreach (var feature in GeoPackage.ReadFeaturesAsync(connection, cancellationToken: TestContext.Current.CancellationToken))
        {
            // The rows are read when the features are returned, not before
            Assert.Equal(index + 1, generated);
            Assert.Equal((long)index, feature.Properties["n"]);
            index++;
            if (index == 10_000)
                break;
        }

        Assert.Equal(10_000, generated);
    }

    [Fact]
    public async Task Documentation_ReadFeaturesAsync()
    {
        #region GeoGeoPackage_ReadFeaturesAsync
        // The layers of a GeoPackage file are its feature tables
        var tables = GeoPackage.GetTables("TestData/places.gpkg");
        Assert.Contains("cities", tables);

        // The rows are read one at a time; with a box, the R-tree spatial index of the table finds the rows to read
        var europe = new GeoBounds(West: -10, South: 35, East: 30, North: 60);
        var names = new List<string?>();
        await foreach (var city in GeoPackage.ReadFeaturesAsync("TestData/places.gpkg", "cities", new GeoPackageReaderOptions { Bounds = europe }))
        {
            names.Add((string?)city.Properties["name"]);
        }

        Assert.Contains("Paris", names);
        Assert.DoesNotContain("Tokyo", names);
        #endregion
    }

    [Fact]
    public void Documentation_Read()
    {
        #region GeoGeoPackage_Read
        var cities = GeoPackage.Read("TestData/places.gpkg", "cities");
        var paris = cities[0];
        Assert.Equal("1", paris.Id); // The primary key of the table
        Assert.Equal(2_102_650, paris.Properties["population"]); // A MEDIUMINT column is an int
        Assert.Equal(new GeoPosition(2.3522, 48.8566), ((GeoPoint)paris.Geometry!).Position);

        // Write the features in another format, such as GeoJSON
        var geoJson = GeoJson.Format(cities);
        #endregion

        Assert.Contains("Paris", geoJson, StringComparison.Ordinal);
    }

    // A GeoPackage geometry without envelope: "GP", version 0, little-endian flags, the SRS id, then the WKB of the point
    private static byte[] CreatePoint(double longitude, double latitude)
    {
        var wkb = WellKnownBinary.Write(new GeoPoint(new GeoPosition(longitude, latitude)));
        var result = new byte[8 + wkb.Length];
        result[0] = (byte)'G';
        result[1] = (byte)'P';
        result[3] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), 4326);
        wkb.CopyTo(result.AsSpan(8));
        return result;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL comes from the tests")]
    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadFeaturesAsync_Cancel_StopsTheQuery(bool useFile)
    {
        // A view that never returns a row
        await using var file = await TestDatabase.CreateAsync("""
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('t', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('t', 'g');
            CREATE VIEW t AS SELECT NULL AS g, (WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c) SELECT count(*) FROM c) AS n;
            """);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        using var connection = new SqliteConnection($"Data Source={file.Path};Pooling=False");
        connection.Open();
        var features = useFile ? GeoPackage.ReadFeaturesAsync(file.Path, cancellationToken: cts.Token) : GeoPackage.ReadFeaturesAsync(connection, cancellationToken: cts.Token);
        var exception = await Assert.ThrowsAsync<OperationCanceledException>(async () => await features.ToListAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None));
        Assert.Equal(cts.Token, exception.CancellationToken);

        // The connection of the caller can still be used
        Execute(connection, "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 100000) SELECT count(*) FROM c");

        Assert.Throws<FormatException>(() => GeoPackage.Read(file.Path, options: new GeoPackageReaderOptions { AllowViews = false }));
        Assert.Equal(["t"], GeoPackage.GetTables(file.Path));
    }

    [Fact]
    public void SQLiteVersion()
    {
        // The native library is the one of the SQLite package, not the older one of Microsoft.Data.Sqlite
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Assert.True(Version.Parse(connection.ServerVersion) >= new Version(3, 55, 0), connection.ServerVersion);
    }

    [Fact]
    public async Task Read_DeeplyNestedViews()
    {
        // Each view reads the previous one through nested subqueries: SQLite rejects the query instead of running out of stack
        var views = string.Concat(Enumerable.Range(0, 200).Select(i => string.Create(CultureInfo.InvariantCulture, $"CREATE VIEW {(i is 199 ? "layer" : $"v{i}")} AS SELECT fid, geom FROM {string.Concat(Enumerable.Repeat("(SELECT * FROM ", 40))}{(i is 0 ? "t" : $"v{i - 1}")}{new string(')', 40)};")));
        await using var file = await TestDatabase.CreateAsync($"""
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('layer', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('layer', 'geom');
            CREATE TABLE t(fid INTEGER PRIMARY KEY, geom BLOB); INSERT INTO t VALUES(1, NULL);
            {views}
            """);
        Assert.Throws<FormatException>(() => GeoPackage.Read(file.Path));
        await Assert.ThrowsAsync<FormatException>(async () => await GeoPackage.ReadFeaturesAsync(file.Path, cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Read_NestedViews_DeepExpressions()
    {
        // SQLite merges the views: the expression of the last one has as many levels as all of them together. The number of
        // levels that it cannot process depends on the size of the stack: the first file is below it, and the second one above.
        foreach (var (count, depth) in new[] { (30, 60), (60, 300) })
        {
            await using var file = await TestDatabase.CreateAsync(CreateNestedViews(count, depth));
            Assert.Equal(["layer"], GeoPackage.GetTables(file.Path));
            Assert.Throws<FormatException>(() => GeoPackage.Read(file.Path));
            await Assert.ThrowsAsync<FormatException>(async () => await GeoPackage.ReadFeaturesAsync(file.Path, cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));
        }

        await using var small = await TestDatabase.CreateAsync(CreateNestedViews(10, 40));
        Assert.Equal("1", Assert.Single(GeoPackage.Read(small.Path)).Id);

        static string CreateNestedViews(int count, int depth) => $"""
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('layer', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('layer', 'geom');
            CREATE VIEW v0 AS SELECT 1 AS n, NULL AS geom;
            {string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"CREATE VIEW v{i} AS SELECT {string.Concat(Enumerable.Repeat("-(", depth))}n{new string(')', depth)} AS n, geom FROM v{i - 1};")))}
            CREATE TABLE layer(fid INTEGER PRIMARY KEY, geom BLOB); INSERT INTO layer VALUES(1, NULL);
            {(depth < 50 ? "" : string.Create(CultureInfo.InvariantCulture, $"DROP TABLE layer; CREATE VIEW layer AS SELECT * FROM v{count};"))}
            """;
    }

    [Theory]
    [InlineData("SELECT fid + fid AS fid, geom FROM {0}")]
    [InlineData("SELECT fid AS \"FID\", geom FROM (SELECT [fid] /* fid */ + `fid` AS fid, geom FROM {0}) WHERE \"fid\" > 0")]
    [InlineData("WITH a AS (SELECT * FROM {0}), b(x, y) AS NOT MATERIALIZED (SELECT CASE WHEN fid IS DISTINCT FROM 5 THEN fid END, geom FROM a) SELECT x fid, y geom FROM b")]
    [InlineData("SELECT (SELECT y + y FROM (SELECT p.fid AS y)) AS fid, geom FROM main.{0} AS p")]
    [InlineData("SELECT abs(fid) AS n, max(fid, 1) AS fid, geom FROM '{0}' WHERE n + n > 0")]
    [InlineData("SELECT a.fid + b.fid AS fid, a.geom FROM {0} a JOIN {0} b ON a.fid = b.fid")]
    public async Task Read_NestedViews_ColumnsUsedSeveralTimes(string view)
    {
        // SQLite copies the expression of a column for each of its uses: the size of the query doubles at each view
        await using var large = await TestDatabase.CreateAsync(CreateNestedViews(view, 40));
        Assert.Equal(["layer"], GeoPackage.GetTables(large.Path));
        Assert.Throws<FormatException>(() => GeoPackage.Read(large.Path));
        await Assert.ThrowsAsync<FormatException>(async () => await GeoPackage.ReadFeaturesAsync(large.Path, cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        // An application cannot limit this work on its own connection
        using var connection = new SqliteConnection($"Data Source={large.Path};Pooling=False");
        connection.Open();
        Assert.Throws<FormatException>(() => GeoPackage.Read(connection));

        await using var small = await TestDatabase.CreateAsync(CreateNestedViews(view, 3));
        Assert.Single(GeoPackage.Read(small.Path));
    }

    [Fact]
    public async Task Read_NestedViews_ColumnsUsedOnce()
    {
        // Many columns, tables and views, whose size is the sum of the ones of the views
        var columns = string.Join(", ", Enumerable.Range(0, 50).Select(i => string.Create(CultureInfo.InvariantCulture, $"c{i} + 1 AS c{i}")));
        await using var file = await TestDatabase.CreateAsync($"""
            CREATE TABLE t({string.Join(", ", Enumerable.Range(0, 50).Select(i => string.Create(CultureInfo.InvariantCulture, $"c{i} INTEGER DEFAULT 0")))});
            {CreateNestedViews($"SELECT p.fid, p.geom, {columns.Replace("c0 + 1 AS c0", "p.c0", StringComparison.Ordinal)} FROM {{0}} AS p", 30, "SELECT 1 AS fid, NULL AS geom, * FROM t")}
            INSERT INTO t(c0) VALUES (5);
            """);
        var feature = Assert.Single(GeoPackage.Read(file.Path));
        Assert.Equal(5L, feature.Properties["c0"]);
        Assert.Equal(30L, feature.Properties["c49"]);
    }

    [Fact]
    public async Task Read_VirtualTable_ColumnsOfViewsUsedSeveralTimes()
    {
        await using var file = await TestDatabase.CreateAsync(CreateNestedViews("SELECT fid + fid AS fid, geom FROM {0}", 40)
            .Replace("CREATE VIEW layer AS SELECT * FROM v40;", "CREATE VIRTUAL TABLE layer USING fts5(geom, content='v40', content_rowid='fid');", StringComparison.Ordinal));
        Assert.Throws<FormatException>(() => GeoPackage.Read(file.Path));
    }

    [Fact]
    public async Task Read_GeneratedColumnsUsedSeveralTimes()
    {
        // SQLite writes the instructions of a generated column for each of its uses
        await using var file = await TestDatabase.CreateAsync(CreateFile(19));
        Assert.Throws<FormatException>(() => GeoPackage.Read(file.Path));

        await using var small = await TestDatabase.CreateAsync(CreateFile(5));
        Assert.Equal(32L, Assert.Single(GeoPackage.Read(small.Path)).Properties["n"]);

        // The same columns, read from the table
        await using var largeTable = await TestDatabase.CreateAsync(CreateFile(19).Replace("'layer'", "'t'", StringComparison.Ordinal));
        Assert.Throws<FormatException>(() => GeoPackage.Read(largeTable.Path));
        await using var smallTable = await TestDatabase.CreateAsync(CreateFile(5).Replace("'layer'", "'t'", StringComparison.Ordinal));
        Assert.Equal(32L, Assert.Single(GeoPackage.Read(smallTable.Path)).Properties["c5"]);

        static string CreateFile(int count) => $"""
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('layer', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('layer', 'geom');
            CREATE TABLE t(fid INTEGER PRIMARY KEY, geom BLOB, c0 AS (fid){string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $", c{i} AS (c{i - 1} + c{i - 1})")))});
            CREATE VIEW layer AS SELECT geom, c{count.ToString(CultureInfo.InvariantCulture)} AS n FROM t;
            INSERT INTO t(fid) VALUES (1);
            """;
    }

    [Fact]
    public void Read_GeneratedColumns()
    {
        using var connection = CreateLayer("""
            CREATE TABLE layer(fid INTEGER PRIMARY KEY, geom BLOB, base MEDIUMINT, stored MEDIUMINT GENERATED ALWAYS AS (base + 1) STORED, virtual MEDIUMINT AS (base + 2), untyped AS (base + 3));
            INSERT INTO layer(geom, base) VALUES (NULL, 2);
            """);
        var feature = Assert.Single(GeoPackage.Read(connection));
        Assert.Equal(["base", "stored", "virtual", "untyped"], feature.Properties.Keys);
        Assert.Equal(3, Assert.IsType<int>(feature.Properties["stored"]));
        Assert.Equal(4, Assert.IsType<int>(feature.Properties["virtual"]));
        Assert.Equal(5L, Assert.IsType<long>(feature.Properties["untyped"]));
    }

    [Fact]
    public void Read_GeneratedGeometryColumn()
    {
        using var connection = CreateLayer($"""
            CREATE TABLE layer(fid INTEGER PRIMARY KEY, data BLOB, geom BLOB AS (data));
            INSERT INTO layer(data) VALUES (x'{Convert.ToHexString(CreatePoint(3, 4))}');
            """);
        Assert.Equal(new GeoPosition(3, 4), Assert.IsType<GeoPoint>(Assert.Single(GeoPackage.Read(connection)).Geometry).Position);
    }

    [Fact]
    public void Read_HiddenColumnsOfVirtualTable()
    {
        // An FTS5 table has two hidden columns: one with the name of the table, and "rank"
        using var connection = CreateLayer("CREATE VIRTUAL TABLE layer USING fts5(geom, name); INSERT INTO layer(geom, name) VALUES (NULL, 'a');");
        Assert.Equal(["name"], Assert.Single(GeoPackage.Read(connection)).Properties.Keys);
    }

    [Theory]
    [InlineData("FLOAT", "1.25", 1.25f)]
    [InlineData("FLOAT", "3", 3f)]
    [InlineData("DOUBLE", "1.25", 1.25d)]
    [InlineData("DOUBLE", "3", 3d)]
    [InlineData("REAL", "1.25", 1.25d)]
    [InlineData("REAL", "3", 3d)]
    public void Read_FloatingPointColumns(string type, string value, object expected)
    {
        using var connection = CreateLayer($"CREATE TABLE layer(fid INTEGER PRIMARY KEY, geom BLOB, value {type}); INSERT INTO layer VALUES (1, NULL, {value});");
        var actual = Assert.Single(GeoPackage.Read(connection)).Properties["value"];
        Assert.NotNull(actual);
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Read_Bounds_OrdinaryTableNamedAsTheIndex(bool allowViews)
    {
        using var connection = CreateLayer($"""
            CREATE TABLE layer(fid INTEGER PRIMARY KEY, geom BLOB);
            INSERT INTO layer VALUES (1, x'{Convert.ToHexString(CreatePoint(1, 2))}');
            CREATE TABLE rtree_layer_geom(id, minx, maxx, miny, maxy);
            """);
        var options = new GeoPackageReaderOptions { AllowViews = allowViews, Bounds = new GeoBounds(0, 0, 3, 3) };
        Assert.Equal("1", Assert.Single(GeoPackage.Read(connection, options: options)).Id);
        options.Bounds = new GeoBounds(5, 5, 6, 6);
        Assert.Empty(GeoPackage.Read(connection, options: options));
    }

    [Theory]
    [InlineData("CREATE VIRTUAL TABLE rtree_layer_geom USING rtree(id, minx, maxx, miny, maxy)", true)]
    [InlineData("create virtual table if not exists \"rtree_layer_geom\"\n\tusing\n  RTREE (id, minx, maxx, miny, maxy)", true)]
    [InlineData("CREATE VIRTUAL TABLE main.[rtree_layer_geom] USING/* index */\"rtree\"(id, minx, maxx, miny, maxy)", true)]
    [InlineData("CREATE VIRTUAL TABLE rtree_layer_geom USING rtree_i32(id, minx, maxx, miny, maxy)", true)]
    [InlineData("CREATE VIRTUAL TABLE rtree_layer_geom USING fts5(id, minx, maxx, miny, maxy, \" USING rtree\")", false)]
    public void Read_Bounds_IndexDeclaration(string index, bool isUsed)
    {
        // The index has no row: a read that uses it returns no feature
        using var connection = CreateLayer($"CREATE TABLE layer(fid INTEGER PRIMARY KEY, geom BLOB); INSERT INTO layer VALUES (1, x'{Convert.ToHexString(CreatePoint(1, 2))}'); {index};");
        Assert.HasCount(isUsed ? 0 : 1, GeoPackage.Read(connection, options: new GeoPackageReaderOptions { Bounds = new GeoBounds(0, 0, 3, 3) }));
    }

    [Fact]
    public void Read_ColumnNames_AsciiCaseOnly()
    {
        // SQLite ignores the case of the ASCII letters only: "géom" and "GÉOM" are two columns
        using var connection = CreateLayer($"""
            UPDATE gpkg_geometry_columns SET column_name = 'géom';
            CREATE TABLE layer(fid INTEGER PRIMARY KEY, "géom" BLOB, "GÉOM" TEXT);
            INSERT INTO layer VALUES (1, x'{Convert.ToHexString(CreatePoint(1, 2))}', 'LABEL');
            """);
        var feature = Assert.Single(GeoPackage.Read(connection));
        Assert.Equal("LABEL", feature.Properties["GÉOM"]);
        Assert.IsType<GeoPoint>(feature.Geometry);

        Execute(connection, "UPDATE gpkg_geometry_columns SET column_name = 'GéOM'");
        feature = Assert.Single(GeoPackage.Read(connection));
        Assert.Equal(["GÉOM"], feature.Properties.Keys);
        Assert.IsType<GeoPoint>(feature.Geometry);
    }

    [Fact]
    public async Task Read_NestedViews_NamesWithNonAsciiCase()
    {
        // The size of "v_é" is checked, not the one of "v_É", which is another view
        await using var file = await TestDatabase.CreateAsync(CreateNestedViews("SELECT fid + fid AS fid, geom FROM {0}", 40)
            .Replace("CREATE VIEW layer AS SELECT * FROM v40;", "CREATE VIEW \"v_é\" AS SELECT * FROM v40; CREATE VIEW \"v_É\" AS SELECT 1 AS fid, NULL AS geom; CREATE VIEW layer AS SELECT * FROM \"v_é\";", StringComparison.Ordinal));
        Assert.Throws<FormatException>(() => GeoPackage.Read(file.Path));
    }

    [Theory]
    [InlineData("UPDATE sqlite_master SET type = 'View' WHERE name = 'v2'")]
    [InlineData("UPDATE sqlite_master SET type = 'VIEW' WHERE name = 'layer'")]
    [InlineData("UPDATE sqlite_master SET type = CAST('view' AS BLOB) WHERE name = 'v2'")]
    [InlineData("UPDATE sqlite_master SET type = CAST('view' AS BLOB) WHERE name = 'layer'")]
    [InlineData("UPDATE sqlite_master SET type = 'view' || char(0) || 'x' WHERE name = 'v2'")]
    [InlineData("UPDATE sqlite_master SET name = CAST(name AS BLOB) WHERE name = 'layer'")]
    [InlineData("UPDATE sqlite_master SET name = name || char(0) || 'x' WHERE name IN ('v2', 'layer')")]
    [InlineData("UPDATE sqlite_master SET sql = CAST(sql AS BLOB) WHERE name IN ('v2', 'layer')")]
    [InlineData("UPDATE sqlite_master SET sql = replace(sql, 'FROM ', 'FROM ' || char(65279)) WHERE name = 'v2'")]
    [InlineData("UPDATE sqlite_master SET sql = replace(sql, 'FROM v1', 'FROM ( ' || char(11) || 'SELECT * FROM v1)') WHERE name = 'v2'")]
    [InlineData("INSERT INTO sqlite_master SELECT type, name, tbl_name, rootpage, 'CREATE VIEW IF NOT EXISTS v2 AS SELECT 1 AS fid, NULL AS geom' FROM sqlite_master WHERE name = 'v2'")]
    [InlineData("INSERT INTO sqlite_master SELECT 'table', name, tbl_name, rootpage, 'CREATE TABLE IF NOT EXISTS layer(fid, geom)' FROM sqlite_master WHERE name = 'layer'")]
    public async Task Read_NestedViews_UnusualSchemaRows(string update)
    {
        // SQLite accepts these rows as views. Without the check of the reader, it processes the 17 views in a short time.
        const string View = "SELECT fid + fid AS fid, geom FROM {0}";
        await using var large = await TestDatabase.CreateAsync(CreateNestedViews(View, 17) + "PRAGMA writable_schema = ON;" + update);
        AssertViewsAreTooLarge(large.Path);

        await using var small = await TestDatabase.CreateAsync(CreateNestedViews(View, 3) + "PRAGMA writable_schema = ON;" + update);
        Assert.Equal("8", Assert.Single(GeoPackage.Read(small.Path)).Properties["fid"]?.ToString());
        Assert.Throws<FormatException>(() => GeoPackage.Read(small.Path, options: new GeoPackageReaderOptions { AllowViews = false }));
    }

    [Fact]
    public async Task Read_NestedViews_NamesThatAreNotValidUtf8()
    {
        // Two views whose names are the same text once decoded: the first one is large
        await using var file = await TestDatabase.CreateAsync(CreateNestedViews("SELECT fid + fid AS fid, geom FROM {0}", 17) + $"""
            CREATE VIEW other AS SELECT 1;
            PRAGMA writable_schema = ON;
            UPDATE sqlite_master SET (name, tbl_name, sql) = ({Text("a", "FE", "")}, {Text("a", "FE", "")}, {Text("CREATE VIEW \"a", "FE", "\" AS SELECT fid, geom FROM v16")}) WHERE name = 'v17';
            UPDATE sqlite_master SET (name, tbl_name, sql) = ({Text("a", "FF", "")}, {Text("a", "FF", "")}, {Text("CREATE VIEW \"a", "FF", "\" AS SELECT 1 AS fid, NULL AS geom")}) WHERE name = 'other';
            UPDATE sqlite_master SET sql = {Text("CREATE VIEW layer AS SELECT * FROM \"a", "FE", "\"")} WHERE name = 'layer';
            """);
        AssertViewsAreTooLarge(file.Path);

        static string Text(string start, string hexadecimal, string end) => $"CAST(x'{Convert.ToHexString(Encoding.UTF8.GetBytes(start))}{hexadecimal}{Convert.ToHexString(Encoding.UTF8.GetBytes(end))}' AS TEXT)";
    }

    [Theory]
    [InlineData("CREATE VIRTUAL TABLE layer USING fts5(geom, content='v{0}', content_rowid='fid'); PRAGMA writable_schema = ON; UPDATE sqlite_master SET sql = replace(sql, 'CREATE VIRTUAL', 'CREATE  VIRTUAL') WHERE name = 'layer'")]
    [InlineData("CREATE VIRTUAL TABLE layer USING fts5(geom, content='v{0}', content_rowid='fid'); PRAGMA writable_schema = ON; UPDATE sqlite_master SET type = 'Table' WHERE name = 'layer'")]
    [InlineData("CREATE VIRTUAL TABLE search USING fts5(geom, content='v{0}', content_rowid='fid'); CREATE VIEW layer AS SELECT * FROM search")]
    [InlineData("CREATE VIRTUAL TABLE search USING fts5(geom, content='v{0}', content_rowid='fid'); CREATE VIEW layer AS SELECT (SELECT count(*) FROM search) AS n, NULL AS geom")]
    public async Task Read_VirtualTable_ReadsLargeViews(string layer)
    {
        await using var large = await TestDatabase.CreateAsync(CreateFile(17));
        AssertViewsAreTooLarge(large.Path);

        await using var small = await TestDatabase.CreateAsync(CreateFile(3));
        Assert.Single(GeoPackage.Read(small.Path));

        string CreateFile(int count)
        {
            var text = count.ToString(CultureInfo.InvariantCulture);
            return CreateNestedViews("SELECT fid + fid AS fid, geom FROM {0}", count)
                .Replace($"CREATE VIEW layer AS SELECT * FROM v{text};", layer.Replace("{0}", text, StringComparison.Ordinal), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("pragma_table_list", "")]
    [InlineData("layer", "DROP VIEW layer; CREATE VIEW layer AS SELECT NULL AS geom, name FROM pragma_table_list")]
    [InlineData("layer", "DROP VIEW layer; CREATE VIEW layer AS SELECT NULL AS geom, name FROM pragma_table_list()")]
    public void Read_ListOfTables_LargeViews(string table, string sql)
    {
        // SQLite prepares a query on each view to list the tables
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(connection, CreateNestedViews("SELECT fid + fid AS fid, geom FROM {0}", 17) + $"UPDATE gpkg_contents SET table_name = '{table}'; UPDATE gpkg_geometry_columns SET table_name = '{table}', column_name = '{(table is "layer" ? "geom" : "name")}'; {sql}");
        Assert.Null(Assert.Throws<FormatException>(() => GeoPackage.Read(connection)).InnerException);
        if (table is not "layer")
        {
            Assert.Contains("too many times", Assert.Throws<FormatException>(() => GeoPackage.Read(connection, options: new GeoPackageReaderOptions { AllowViews = false })).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Read_LargeViewsThatTheLayerDoesNotRead()
    {
        await using var file = await TestDatabase.CreateAsync(CreateNestedViews("SELECT fid + fid AS fid, geom FROM {0}", 17)
            .Replace("CREATE VIEW layer AS SELECT * FROM v17;", "CREATE TABLE t(fid INTEGER PRIMARY KEY, geom BLOB); INSERT INTO t VALUES (1, NULL); CREATE VIEW layer AS SELECT t.* FROM t, json_each('[1]');", StringComparison.Ordinal));
        Assert.Single(GeoPackage.Read(file.Path));
    }

    /// <summary>Asserts that the reader rejects the file, and not SQLite, which would have processed the views.</summary>
    private static void AssertViewsAreTooLarge(string path)
    {
        var exception = Assert.Throws<FormatException>(() => GeoPackage.Read(path));
        Assert.Contains("too many times", exception.Message, StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
    }

    /// <summary>Creates a database in memory whose feature table is "layer", with the geometry column "geom".</summary>
    private static SqliteConnection CreateLayer(string sql)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        try
        {
            connection.Open();
            Execute(connection, """
                CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('layer', 'features');
                CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('layer', 'geom');
                """ + sql);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Creates a file whose layer is the last view of a chain. "{0}" is the name of the previous view.</summary>
    private static string CreateNestedViews(string view, int count, string first = "SELECT 1 AS fid, NULL AS geom")
        => $"""
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('layer', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('layer', 'geom');
            CREATE VIEW v0 AS {first};
            {string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"CREATE VIEW v{i} AS {view.Replace("{0}", string.Create(CultureInfo.InvariantCulture, $"v{i - 1}"), StringComparison.Ordinal)};")))}
            CREATE VIEW layer AS SELECT * FROM v{count.ToString(CultureInfo.InvariantCulture)};
            """;

    [Fact]
    public async Task Read_DeepExpressionsOutsideOfTheQuery()
    {
        // The objects of the schema that the query does not read can have deep expressions
        var condition = string.Join(" OR ", Enumerable.Range(0, 200).Select(i => string.Create(CultureInfo.InvariantCulture, $"name = '{i}'")));
        await using var file = await TestDatabase.CreateAsync($"""
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('t', 'features'), ('v', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('t', 'g'), ('v', 'g');
            CREATE TABLE t(fid INTEGER PRIMARY KEY, g BLOB, name TEXT CHECK ({condition}));
            CREATE TRIGGER trigger_t BEFORE UPDATE ON t WHEN NEW.{condition.Replace("OR ", "OR NEW.", StringComparison.Ordinal)} BEGIN SELECT 1; END;
            CREATE VIEW v AS SELECT * FROM t WHERE {condition};
            INSERT INTO t VALUES(1, NULL, '5');
            """);
        Assert.Equal("5", Assert.Single(GeoPackage.Read(file.Path, "t")).Properties["name"]);
        Assert.Throws<FormatException>(() => GeoPackage.Read(file.Path, "v"));

        // A connection of the application keeps its limits
        using var connection = new SqliteConnection($"Data Source={file.Path};Pooling=False");
        connection.Open();
        Assert.Equal("5", Assert.Single(GeoPackage.Read(connection, "v")).Properties["name"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Read_AllowViews_VirtualTables(bool useFile)
    {
        // The FTS5 table "search" reads its rows from a view
        await using var file = await TestDatabase.CreateAsync("""
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('search', 'features'), ('points', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('search', 'geom'), ('points', 'geom');
            CREATE VIEW v AS SELECT 1 AS id, NULL AS geom, 'a' AS name;
            CREATE VIRTUAL TABLE search USING fts5(geom, name, content='v', content_rowid='id');
            CREATE TABLE points(fid INTEGER PRIMARY KEY, geom BLOB); INSERT INTO points VALUES(1, x'47500001E6100000010100000000000000000008400000000000001040');
            CREATE VIEW ids AS SELECT 1 AS id, 3 AS minx, 3 AS maxx, 4 AS miny, 4 AS maxy;
            CREATE VIRTUAL TABLE rtree_points_geom USING fts5(id, minx, maxx, miny, maxy, content='ids', content_rowid='id');
            """);
        using var connection = new SqliteConnection($"Data Source={file.Path};Pooling=False");
        connection.Open();
        Assert.Equal("a", Assert.Single(Read("search", new GeoPackageReaderOptions())).Properties["name"]);

        var options = new GeoPackageReaderOptions { AllowViews = false };
        Assert.Throws<FormatException>(() => Read("search", options));
        Assert.Equal("1", Assert.Single(Read("points", options)).Id);

        // The index is not an R-tree: the rows are read instead
        options.Bounds = new GeoBounds(2, 3, 4, 5);
        Assert.Equal("1", Assert.Single(Read("points", options)).Id);
        options.Bounds = new GeoBounds(12, 13, 14, 15);
        Assert.Empty(Read("points", options));

        // Also when the views are allowed
        options = new GeoPackageReaderOptions { Bounds = new GeoBounds(2, 3, 4, 5) };
        Execute(connection, "DROP VIEW ids; CREATE VIEW ids AS SELECT 1 AS id, 13 AS minx, 13 AS maxx, 14 AS miny, 14 AS maxy;");
        Assert.Equal("1", Assert.Single(Read("points", options)).Id);

        // An R-tree is a virtual table that reads only its own rows
        Assert.Equal(["Paris"], GeoPackage.Read(GetPath("places.gpkg"), "cities", new GeoPackageReaderOptions { AllowViews = false, Bounds = new GeoBounds(2, 48, 3, 49) }).Select(city => city.Properties["name"]));

        GeoFeatureCollection Read(string table, GeoPackageReaderOptions options) => useFile ? GeoPackage.Read(file.Path, table, options) : GeoPackage.Read(connection, table, options);
    }

    [Fact]
    public void Read_SystemTablesAreNotVirtualTables()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(connection, """
            CREATE VIEW v AS SELECT 1 AS id, 't' AS table_name, 'features' AS data_type, 'g' AS column_name;
            CREATE TABLE t(fid INTEGER PRIMARY KEY, g BLOB);
            CREATE VIRTUAL TABLE gpkg_contents USING fts5(table_name, data_type, content='v', content_rowid='id');
            """);
        Assert.Throws<FormatException>(() => GeoPackage.GetTables(connection));
        Execute(connection, """
            DROP TABLE gpkg_contents;
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('t', 'features');
            CREATE VIRTUAL TABLE gpkg_geometry_columns USING fts5(table_name, column_name, content='v', content_rowid='id');
            """);
        Assert.Throws<FormatException>(() => GeoPackage.Read(connection));
    }

    [Fact]
    public async Task Read_MaxValueLength()
    {
        await using var file = await TestDatabase.CreateAsync("""
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('t', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('t', 'g');
            CREATE VIEW t AS WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 20) SELECT NULL AS g, zeroblob(200000000) AS data FROM c;
            """);
        Assert.Throws<FormatException>(() => GeoPackage.Read(file.Path));
        await Assert.ThrowsAsync<FormatException>(async () => await GeoPackage.ReadFeaturesAsync(file.Path, cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        // A value that is in the file
        await using var stored = await TestDatabase.CreateAsync("""
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('t', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('t', 'g');
            CREATE TABLE t(fid INTEGER PRIMARY KEY, g BLOB, data BLOB); INSERT INTO t VALUES(1, NULL, zeroblob(100000));
            """);
        Assert.HasCount(100_000, Assert.IsType<byte[]>(Assert.Single(GeoPackage.Read(stored.Path)).Properties["data"]));
        Assert.HasCount(1, GeoPackage.Read(stored.Path, options: new GeoPackageReaderOptions { MaxValueLength = 200_000 }));
        Assert.Throws<FormatException>(() => GeoPackage.Read(stored.Path, options: new GeoPackageReaderOptions { MaxValueLength = 50_000 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GeoPackageReaderOptions { MaxValueLength = 0 });
    }

    [Fact]
    public void Read_SystemTablesAreNotViews()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(connection, "CREATE VIEW gpkg_contents AS SELECT 't' AS table_name, 'features' AS data_type; CREATE TABLE t(fid INTEGER PRIMARY KEY, g BLOB);");
        Assert.Throws<FormatException>(() => GeoPackage.GetTables(connection));
        Execute(connection, """
            DROP VIEW gpkg_contents;
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('t', 'features');
            CREATE VIEW gpkg_geometry_columns AS SELECT 't' AS table_name, 'g' AS column_name;
            """);
        Assert.Throws<FormatException>(() => GeoPackage.Read(connection));
    }

    [Fact]
    public void Read_NullTableName()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(connection, "CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES(NULL, 'features')");
        Assert.Empty(GeoPackage.GetTables(connection));
        Assert.Throws<FormatException>(() => GeoPackage.Read(connection));
    }

    [Fact]
    public void Read_DateTime()
    {
        AssertValue("2024-05-06T07:08:09.123Z", new DateTimeOffset(2024, 5, 6, 7, 8, 9, 123, TimeSpan.Zero));
        AssertValue("2024-05-06T07:08:09", new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero));
        AssertValue("2024-05-06 07:08:09+02:00", new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.FromHours(2)));
        AssertValue("2024-05-06T07:08Z", new DateTimeOffset(2024, 5, 6, 7, 8, 0, TimeSpan.Zero));
        AssertValue("2024-05-06", new DateTimeOffset(2024, 5, 6, 0, 0, 0, TimeSpan.Zero));

        // .NET would complete them with the current day or year
        AssertValue("10:30", "10:30");
        AssertValue("5/6", "5/6");
        AssertValue("May 2024", "May 2024");
        AssertValue("2024-13-01T00:00:00Z", "2024-13-01T00:00:00Z");

        static void AssertValue(string text, object expected)
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            Execute(connection, $"""
                CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('t', 'features');
                CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('t', 'g');
                CREATE TABLE t(fid INTEGER PRIMARY KEY, g BLOB, date DATETIME); INSERT INTO t VALUES(1, NULL, '{text}');
                """);
            Assert.Equal(expected, Assert.Single(GeoPackage.Read(connection)).Properties["date"]);
        }
    }

    [Fact]
    public void Read_Bounds_Envelope()
    {
        // The geometry after the envelope is not valid: reading it throws
        byte[] invalid = [9, 9, 9, 9];
        Assert.Empty(Read(0, 1, 0, 1, invalid, isLittleEndian: true));
        Assert.Empty(Read(0, 1, 0, 1, invalid, isLittleEndian: false));
        Assert.Throws<FormatException>(() => Read(0, 10, 0, 10, invalid));

        // An envelope that cannot be the bounds of a geometry is not used
        var point = WellKnownBinary.Write(new GeoPoint(new(10, 10)));
        Assert.HasCount(1, Read(double.NaN, double.NaN, double.NaN, double.NaN, point));
        Assert.HasCount(1, Read(1, 0, 0, 1, point));
        Assert.HasCount(1, Read(0, 1, 1, 0, point));
        Assert.HasCount(1, Read(double.NegativeInfinity, 0, 0, 1, point));
        Assert.HasCount(1, Read(10, 10, 10, 10, point));

        static GeoFeatureCollection Read(double minX, double maxX, double minY, double maxY, byte[] wkb, bool isLittleEndian = true)
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            CreateShapes(connection, [CreateGeometry([minX, maxX, minY, maxY], wkb, isLittleEndian)]);
            return GeoPackage.Read(connection, options: new GeoPackageReaderOptions { Bounds = new GeoBounds(9, 9, 11, 11) });
        }
    }

    [Fact]
    public void Read_Bounds_EnvelopeOutsideTheBox_DoesNotAllocateTheGeometry()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var geometries = Enumerable.Range(0, 1_000).Select(i =>
        {
            var line = new GeoLineString(Enumerable.Range(0, 1_000).Select(j => new GeoPosition(i * 0.1, j * 0.01)));
            return CreateGeometry([i * 0.1, i * 0.1, 0, 9.99], WellKnownBinary.Write(line), isLittleEndian: true);
        });
        CreateShapes(connection, geometries);

        // 16 MB of geometries
        var options = new GeoPackageReaderOptions { Bounds = new GeoBounds(49.95, 0, 50.05, 10) };
        GeoPackage.Read(connection, options: options);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var features = GeoPackage.Read(connection, options: options);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000_000);
        Assert.Equal("501", Assert.Single(features).Id);
    }

    private static void CreateShapes(SqliteConnection connection, IEnumerable<byte[]> geometries)
    {
        Execute(connection, """
            CREATE TABLE gpkg_contents(table_name TEXT, data_type TEXT); INSERT INTO gpkg_contents VALUES('t', 'features');
            CREATE TABLE gpkg_geometry_columns(table_name TEXT, column_name TEXT); INSERT INTO gpkg_geometry_columns VALUES('t', 'g');
            CREATE TABLE t(fid INTEGER PRIMARY KEY, g BLOB);
            """);
        using var transaction = connection.BeginTransaction();
        foreach (var geometry in geometries)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO t(g) VALUES ($geometry)";
            command.Parameters.AddWithValue("$geometry", geometry);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    // The envelope has the bounds: minx, maxx, miny, maxy
    private static byte[] CreateGeometry(double[] envelope, byte[] wkb, bool isLittleEndian)
    {
        var header = new byte[40];
        header[0] = (byte)'G';
        header[1] = (byte)'P';
        header[3] = (byte)(isLittleEndian ? 0b11 : 0b10);
        for (var i = 0; i < envelope.Length; i++)
        {
            var value = header.AsSpan(8 + (i * 8));
            if (isLittleEndian)
            {
                BinaryPrimitives.WriteDoubleLittleEndian(value, envelope[i]);
            }
            else
            {
                BinaryPrimitives.WriteDoubleBigEndian(value, envelope[i]);
            }
        }

        return [.. header, .. wkb];
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".gpkg");

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The caller disposes the database")]
        public static async Task<TestDatabase> CreateAsync(string sql)
        {
            var database = new TestDatabase();
            try
            {
                await using var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False");
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                Execute(connection, sql);
                return database;
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        public ValueTask DisposeAsync()
        {
            System.IO.File.Delete(Path);
            return ValueTask.CompletedTask;
        }
    }
}
