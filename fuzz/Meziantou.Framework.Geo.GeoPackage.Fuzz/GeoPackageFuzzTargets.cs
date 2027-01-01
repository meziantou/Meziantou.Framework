using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Geo;
using Microsoft.Data.Sqlite;
using static Meziantou.Framework.GeoPackageFuzz.GeoFeatureDescriber;

namespace Meziantou.Framework.GeoPackageFuzz;

/// <summary>
/// The GeoPackage reader rejects an invalid file or geometry with a <see cref="FormatException"/> and never throws anything
/// else. The streaming reader returns the features of the reader of a whole table, and a box selects the features whose
/// bounds intersect it.
/// </summary>
public static class GeoPackageFuzzTargets
{
    private const string TestDataPrefix = "TestData/";

    private const int MaxTables = 4;

    private static readonly string FilePath = Path.Combine(Path.GetTempPath(), $"meziantou-geopackage-fuzz-{Environment.ProcessId}.gpkg");

    // The tests run the targets in parallel
    private static readonly string ViewsFilePath = Path.Combine(Path.GetTempPath(), $"meziantou-geopackage-views-fuzz-{Environment.ProcessId}.gpkg");

    private static readonly byte[][] Tokens =
    FuzzDictionary.Binary([
        "SQLite format 3\u0000", "gpkg_contents", "gpkg_geometry_columns", "features", "rtree_", "table_name", "column_name", "data_type", "GP\u0000\u0001", "GP\u0000\u0003", "GP\u0000\u0005", "GP\u0000\u0011", "GP\u0000!",
        "æ\u0010\u0000\u0000", "\u0001\u0001\u0000\u0000\u0000", "\u0001é\u0003\u0000\u0000", "\u0001¹\u000B\u0000\u0000", "\u0000\u0000\u0000\u0000\u0000\u0000ø\u007F",
        "BOOLEAN", "TINYINT", "SMALLINT", "MEDIUMINT", "INTEGER", "FLOAT", "DOUBLE", "REAL", "TEXT", "BLOB", "DATE", "DATETIME", "2024-02-29", "2024-02-29T13:45:00Z",
    ]);

    /// <summary>
    /// <c>data</c>: a GeoPackage file. <see cref="GeoPackage.GetTables(string)"/> and <see cref="GeoPackage.Read(string, string?, GeoPackageReaderOptions?)"/>
    /// reject an invalid file with a <see cref="FormatException"/>, and <see cref="GeoPackage.ReadFeaturesAsync(string, string?, GeoPackageReaderOptions?, CancellationToken)"/>
    /// returns the features of <c>Read</c>, or fails when it fails. Without the views, a table is rejected or gives the same features.
    /// </summary>
    [FuzzTarget("geo-geopackage", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetFileSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void FileTarget(ReadOnlySpan<byte> data)
    {
        File.WriteAllBytes(FilePath, data);
        IReadOnlyList<string> tables;
        try
        {
            tables = GeoPackage.GetTables(FilePath);
        }
        catch (FormatException)
        {
            return;
        }

        foreach (var table in tables.Take(MaxTables))
        {
            GeoFeatureCollection? expected;
            try
            {
                expected = GeoPackage.Read(FilePath, table);
            }
            catch (FormatException)
            {
                expected = null;
            }

            var (actual, error) = ReadAll(() => GeoPackage.ReadFeaturesAsync(FilePath, table));
            FuzzAssert.Equal(expected is null, error is not null, $"GeoPackage.Read and GeoPackage.ReadFeaturesAsync disagree on whether the table '{table}' is valid: {error?.Message}");
            if (expected is not null)
            {
                FuzzAssert.Equal(table, expected.Name, "The collection is not named after its table");
                Exercise(expected);
                FuzzAssert.Equal(Describe(expected), Describe(actual), "GeoPackage.ReadFeaturesAsync returns other features than GeoPackage.Read");
            }

            // Without the views, a table is rejected or gives the same features
            var (tableFeatures, tableError) = ReadAll(() => GeoPackage.ReadFeaturesAsync(FilePath, table, new GeoPackageReaderOptions { AllowViews = false }));
            if (tableError is null)
            {
                FuzzAssert.True(expected is not null, $"A read without the views accepts the table '{table}', which GeoPackage.Read rejects");
                FuzzAssert.Equal(Describe(actual), Describe(tableFeatures), "A read without the views returns other features");
            }
        }
    }

    /// <summary>
    /// <c>west, south, east, north, geometry</c>: a GeoPackage geometry (its header, then the WKB), in a table of a database
    /// in memory. A geometry that is not valid throws a <see cref="FormatException"/>; a read with the box returns the
    /// feature exactly when the bounds of its geometry intersect the box (the table has no spatial index, but an empty
    /// ordinary table has its name), whether the geometry has an envelope or not.
    /// </summary>
    [FuzzTarget("geo-geopackage-geometry")]
    [FuzzSeedSource(nameof(GetGeometrySeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void GeometryTarget(ReadOnlySpan<byte> data)
    {
        var box = ReadBox(ref data);

        // An odd number of columns in the box turns it inside out: it then crosses the 180th meridian
        if (((int)(box.East - box.West) & 1) is 1)
        {
            box = box with { West = box.East, East = box.West };
        }

        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE gpkg_contents (table_name TEXT NOT NULL PRIMARY KEY, data_type TEXT NOT NULL);
                CREATE TABLE gpkg_geometry_columns (table_name TEXT NOT NULL, column_name TEXT NOT NULL);
                CREATE TABLE shapes (fid INTEGER PRIMARY KEY, geom BLOB, name TEXT);
                INSERT INTO gpkg_contents VALUES ('shapes', 'features');
                INSERT INTO gpkg_geometry_columns VALUES ('shapes', 'geom');
                INSERT INTO shapes VALUES (1, $geometry, 'shape');
                CREATE TABLE rtree_shapes_geom (id, minx, maxx, miny, maxy);
                """;
            command.Parameters.AddWithValue("$geometry", data.ToArray());
            command.ExecuteNonQuery();
        }

        GeoFeatureCollection features;
        try
        {
            features = GeoPackage.Read(connection);
        }
        catch (FormatException)
        {
            return;
        }

        var feature = features.Single();
        FuzzAssert.Equal("1", feature.Id, "The identifier of the feature is not its primary key");
        FuzzAssert.Equal("shape", feature.Properties["name"], "The property of the feature is not its column");
        Exercise(features);

        var geometryBounds = feature.Geometry?.GetBounds();
        var intersects = geometryBounds is { } bounds && box.Intersects(bounds);
        var hasEnvelope = data.Length > 3 && ((data[3] >> 1) & 0b111) is not 0;
        var bounded = GeoPackage.Read(connection, options: new GeoPackageReaderOptions { Bounds = box });
        if (hasEnvelope)
        {
            // The envelope of the input can be any one: the reader skips the feature when it does not intersect the box
            FuzzAssert.True(intersects || bounded.Count is 0, "A read with a box returns a feature whose bounds do not intersect the box");
        }
        else
        {
            FuzzAssert.Equal(intersects ? 1 : 0, bounded.Count, "A read with a box does not return the feature exactly when its bounds intersect the box");
        }

        // The same geometry, with its bounds as envelope. The WKB writer rejects the numbers that are not finite.
        if (feature.Geometry is not null && geometryBounds is { } envelope && feature.Geometry.GetPositions().All(IsFinite))
        {
            byte[] withEnvelope = [(byte)'G', (byte)'P', 0, 0b11, .. new byte[4], .. BitConverter.GetBytes(envelope.West), .. BitConverter.GetBytes(envelope.East), .. BitConverter.GetBytes(envelope.South), .. BitConverter.GetBytes(envelope.North), .. WellKnownBinary.Write(feature.Geometry)];
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "UPDATE shapes SET geom = $geometry";
                command.Parameters.AddWithValue("$geometry", withEnvelope);
                command.ExecuteNonQuery();
            }

            bounded = GeoPackage.Read(connection, options: new GeoPackageReaderOptions { Bounds = box });
            FuzzAssert.Equal(intersects ? 1 : 0, bounded.Count, "A read with a box does not return the feature exactly when its envelope intersects the box");
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "UPDATE shapes SET geom = $geometry";
                command.Parameters.AddWithValue("$geometry", data.ToArray());
                command.ExecuteNonQuery();
            }
        }

        var (streamed, error) = ReadAll(() => GeoPackage.ReadFeaturesAsync(connection));
        FuzzAssert.True(error is null, $"GeoPackage.ReadFeaturesAsync fails where GeoPackage.Read succeeds: {error?.Message}");
        FuzzAssert.Equal(Describe(features), Describe(streamed), "GeoPackage.ReadFeaturesAsync returns another feature than GeoPackage.Read");
    }

    /// <summary>
    /// <c>choices</c>: each byte is a choice of the generator of a file whose feature table is a view, which reads other views,
    /// subqueries and common table expressions. SQLite merges them in one query: the reader rejects the file before that, or
    /// SQLite prepares the query in a short time. The tables have no row, and the token stops the query, but not its preparation.
    /// </summary>
    [FuzzTarget("geo-geopackage-views", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetViewsSeeds))]
    internal static void ViewsTarget(ReadOnlySpan<byte> data)
    {
        var schema = ViewSchemaGenerator.Generate(data);
        byte[] file;
        try
        {
            file = CreateFile(schema);
        }
        catch (SqliteException)
        {
            // SQLite only checks the syntax of a view when it is created
            FuzzAssert.Fail("SQLite rejects the generated schema: " + schema);
            return;
        }

        File.WriteAllBytes(ViewsFilePath, file);
        FuzzAssert.Equal("layer", GeoPackage.GetTables(ViewsFilePath).Single(), "The feature table is not the one of the file");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            _ = ReadAll(() => GeoPackage.ReadFeaturesAsync(ViewsFilePath, "layer", cancellationToken: cts.Token));
        }
        catch (OperationCanceledException)
        {
        }

        var (_, error) = ReadAll(() => GeoPackage.ReadFeaturesAsync(ViewsFilePath, "layer", new GeoPackageReaderOptions { AllowViews = false }));
        FuzzAssert.True(error is not null, "A read without the views accepts a view");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetViewsSeeds()
    {
        yield return ("empty", []);
        for (var i = 0; i < 8; i++)
        {
            var data = new byte[256];
            for (var j = 0; j < data.Length; j++)
            {
                data[j] = (byte)((((j + 1) * 2654435761L) + (i * 40503L)) >> 13);
            }

            yield return (string.Create(CultureInfo.InvariantCulture, $"mixed-{i}"), data);
        }
    }

    private static bool IsFinite(GeoPosition position) => double.IsFinite(position.Longitude) && double.IsFinite(position.Latitude) && double.IsFinite(position.Altitude ?? 0) && double.IsFinite(position.Measure ?? 0);

    private static IEnumerable<(string Name, byte[] Data)> GetFileSeeds()
    {
        foreach (var (name, data) in GetTestFiles())
        {
            yield return (name, data);
        }

        yield return ("view", CreateFile("CREATE TABLE t(fid INTEGER PRIMARY KEY, geom BLOB, name TEXT); INSERT INTO t VALUES (1, NULL, 'a'); CREATE VIEW layer AS SELECT fid, geom, name || 'b' AS name FROM t;"));
        yield return ("nested-views", CreateFile($"""
            CREATE VIEW v0 AS SELECT 1 AS fid, NULL AS geom;
            {string.Concat(Enumerable.Range(1, 60).Select(i => string.Create(CultureInfo.InvariantCulture, $"CREATE VIEW v{i} AS SELECT {string.Concat(Enumerable.Repeat("-(", 300))}fid{new string(')', 300)} AS fid, geom FROM v{i - 1};")))}
            CREATE VIEW layer AS SELECT * FROM v60;
            """));
        yield return ("views-using-a-column-twice", CreateFile(CreateViewsUsingAColumnTwice(40) + "CREATE VIEW layer AS SELECT * FROM v40;"));

        // SQLite accepts the rows of these views, or reads them for another table
        foreach (var (name, sql) in new[]
        {
            ("type-case", "CREATE VIEW layer AS SELECT * FROM v17; PRAGMA writable_schema = ON; UPDATE sqlite_master SET type = 'View' WHERE type = 'view'"),
            ("type-blob", "CREATE VIEW layer AS SELECT * FROM v17; PRAGMA writable_schema = ON; UPDATE sqlite_master SET type = CAST(type AS BLOB) WHERE name = 'v9'"),
            ("name-nul", "CREATE VIEW layer AS SELECT * FROM v17; PRAGMA writable_schema = ON; UPDATE sqlite_master SET name = name || char(0) || 'x' WHERE name = 'layer'"),
            ("same-name", "CREATE VIEW layer AS SELECT * FROM v17; PRAGMA writable_schema = ON; INSERT INTO sqlite_master SELECT type, name, tbl_name, rootpage, 'CREATE VIEW IF NOT EXISTS v9 AS SELECT 1 AS fid, NULL AS geom' FROM sqlite_master WHERE name = 'v9'"),
            ("byte-order-mark", "CREATE VIEW layer AS SELECT * FROM v17; PRAGMA writable_schema = ON; UPDATE sqlite_master SET sql = replace(sql, 'FROM ', 'FROM ' || char(65279)) WHERE name = 'v9'"),
            ("full-text-search", "CREATE VIRTUAL TABLE search USING fts5(geom, content='v17', content_rowid='fid'); CREATE VIEW layer AS SELECT * FROM search"),
            ("list-of-tables", "UPDATE gpkg_contents SET table_name = 'pragma_table_list'; UPDATE gpkg_geometry_columns SET table_name = 'pragma_table_list', column_name = 'name'"),
        })
        {
            yield return ("large-views-" + name, CreateFile(CreateViewsUsingAColumnTwice(17) + sql));
        }

        yield return ("generated-columns", CreateFile("CREATE TABLE layer(fid INTEGER PRIMARY KEY, geom BLOB, base MEDIUMINT, stored MEDIUMINT GENERATED ALWAYS AS (base + 1) STORED, virtual FLOAT AS (base + 0.25), untyped AS (stored + stored)); INSERT INTO layer(base) VALUES (2), (3);"));
        yield return ("generated-columns-used-several-times", CreateFile($"""
            CREATE TABLE layer(fid INTEGER PRIMARY KEY, geom BLOB, c0 AS (fid){string.Concat(Enumerable.Range(1, 19).Select(i => string.Create(CultureInfo.InvariantCulture, $", c{i} AS (c{i - 1} + c{i - 1})")))});
            INSERT INTO layer(fid) VALUES (1);
            """));
        yield return ("floating-point-columns", CreateFile("CREATE TABLE layer(fid INTEGER PRIMARY KEY, geom BLOB, f FLOAT, d DOUBLE, r REAL); INSERT INTO layer(f, d, r) VALUES (1.25, 1.25, 1.25), (3, 3, 3);"));
        yield return ("column-names-with-non-ascii-case", CreateFile("UPDATE gpkg_geometry_columns SET column_name = 'géom'; CREATE TABLE layer(fid INTEGER PRIMARY KEY, \"géom\" BLOB, \"GÉOM\" TEXT); INSERT INTO layer VALUES (1, NULL, 'a');"));
        yield return ("full-text-search-of-a-view", CreateFile("CREATE VIEW v AS SELECT 1 AS id, NULL AS geom, 'a' AS name; CREATE VIRTUAL TABLE layer USING fts5(geom, name, content='v', content_rowid='id');"));

        static string CreateViewsUsingAColumnTwice(int count) => $"""
            CREATE VIEW v0 AS SELECT 1 AS fid, NULL AS geom;
            {string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"CREATE VIEW v{i} AS SELECT fid + fid AS fid, geom FROM v{i - 1};")))}

            """;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The schemas are constants of the seeds")]
    private static byte[] CreateFile(string schema)
    {
        var path = Path.Combine(Path.GetTempPath(), $"meziantou-geopackage-fuzz-{Guid.NewGuid():N}.gpkg");
        try
        {
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE gpkg_contents (table_name TEXT, data_type TEXT);
                    CREATE TABLE gpkg_geometry_columns (table_name TEXT, column_name TEXT);
                    INSERT INTO gpkg_contents VALUES ('layer', 'features');
                    INSERT INTO gpkg_geometry_columns VALUES ('layer', 'geom');
                    """ + schema;
                command.ExecuteNonQuery();
            }

            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGeometrySeeds()
    {
        byte[] box = [0x80, 0x80, 0x7F, 0x7F];
        yield return ("point", [.. box, .. Header(envelope: 0), .. WellKnownBinary.Write(new GeoPoint(new GeoPosition(2.35, 48.86)))]);
        yield return ("point-z", [.. box, .. Header(envelope: 0), .. WellKnownBinary.Write(new GeoPoint(new GeoPosition(2.35, 48.86, 35)))]);
        yield return ("empty", [.. box, (byte)'G', (byte)'P', 0, 0x11, 0xE6, 0x10, 0, 0]);
        yield return ("polygon-envelope", [1, 1, 3, 3, .. Header(envelope: 1), .. BitConverter.GetBytes(0.0), .. BitConverter.GetBytes(4.0), .. BitConverter.GetBytes(0.0), .. BitConverter.GetBytes(4.0), .. WellKnownBinary.Write(new GeoPolygon([[new(0, 0), new(4, 0), new(4, 4), new(0, 0)]]))]);
        yield return ("line-envelope-zm", [.. box, .. Header(envelope: 4), .. new byte[64], .. WellKnownBinary.Write(new GeoLineString([new(0, 0) { Measure = 1 }, new(1, 1) { Measure = 2 }]))]);

        // "GP", version 0, the flags (little-endian, the envelope contents indicator), the SRS id 4326
        static byte[] Header(int envelope)
        {
            var header = new byte[8];
            header[0] = (byte)'G';
            header[1] = (byte)'P';
            header[3] = (byte)(1 | (envelope << 1));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 4326);
            return header;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTestFiles()
    {
        var assembly = typeof(GeoPackageFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(TestDataPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, resourceName);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (resourceName[TestDataPrefix.Length..], memory.ToArray());
        }
    }
}
