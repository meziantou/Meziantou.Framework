using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Meziantou.Framework.Geo.Internals;

[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The table and column names come from the GeoPackage tables and are quoted by Quote; the values are parameters")]
internal static class GeoPackageReader
{
    /// <summary>
    /// The largest depth of an expression, and of nested views and subqueries. SQLite merges the views and the subqueries that
    /// a query reads in one query, whose expressions can be as deep as the product of the two, and walks them recursively:
    /// from about 3,200 levels, the preparation of the query does not end or overflows the stack.
    /// </summary>
    private const int MaxExpressionDepth = 50;

    /// <summary>
    /// The largest number of instructions of a query. SQLite writes the expression of a generated column for each use of the
    /// column, also in the expression of another one: the number doubles at each column that uses the previous one twice.
    /// </summary>
    private const int MaxInstructions = 1_000_000;

    /// <summary>
    /// The tables and the views of the schema. SQLite creates them from their statement, and rejects the schema when the type and
    /// the name of the row are not the ones of the statement. It compares them without the case of the ASCII letters, as texts that
    /// end at their first NUL, whatever their storage class: <c>format</c> gives the same text.
    /// </summary>
    private const string SchemaQuery = "SELECT format('%s', type) AS type, format('%s', name) AS name, sql FROM sqlite_master WHERE format('%s', type) COLLATE NOCASE IN ('table', 'view') AND sql IS NOT NULL";

    // The forms of ISO 8601 that the tools write. The parser of .NET completes a text that has no date with the current one.
    private static readonly string[] DateTimeFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
        "yyyy-MM-dd' 'HH:mm:ss.FFFFFFFK",
        "yyyy-MM-dd'T'HH:mmK",
        "yyyy-MM-dd' 'HH:mmK",
        "yyyy-MM-dd",
    ];

    /// <summary>Protects a connection to a file, that may not be trusted, before its schema is read: https://www.sqlite.org/security.html.</summary>
    public static void ProtectConnection(SqliteConnection connection, GeoPackageReaderOptions? options)
    {
        raw.sqlite3_limit(connection.Handle, raw.SQLITE_LIMIT_LENGTH, options?.MaxValueLength ?? GeoPackageReaderOptions.DefaultMaxValueLength);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA trusted_schema = OFF";
        command.ExecuteNonQuery();

        // SQLite parses the whole schema for its first query: with the limit set after it, only the views that a query reads are limited
        command.CommandText = "SELECT 1 FROM sqlite_master LIMIT 1";
        command.ExecuteNonQuery();
        raw.sqlite3_limit(connection.Handle, raw.SQLITE_LIMIT_EXPR_DEPTH, MaxExpressionDepth);
        raw.sqlite3_limit(connection.Handle, raw.SQLITE_LIMIT_VDBE_OP, MaxInstructions);

        // A virtual table can read a view too, such as an FTS5 table with an external content
        if (options is { AllowViews: false })
        {
            raw.sqlite3_db_config(connection.Handle, raw.SQLITE_DBCONFIG_ENABLE_VIEW, 0, out _);
        }
    }

    public static List<string> GetTables(SqliteConnection connection)
    {
        if (GetObjectKind(connection, "gpkg_contents") is not ObjectKind.Table)
            throw new FormatException("The database is not a GeoPackage: it has no gpkg_contents table.");

        var tables = new List<string>();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT table_name FROM gpkg_contents WHERE data_type = 'features' AND table_name IS NOT NULL ORDER BY rowid";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    /// <summary>Prepares the query of the features of a table, in the order of its primary key, and only the ones of a box when the table has an R-tree.</summary>
    public static GeoPackageTable OpenTable(SqliteConnection connection, string? tableName, GeoPackageReaderOptions? options)
    {
        var tables = GetTables(connection);
        string table;
        if (tableName is null)
        {
            table = tables.Count switch
            {
                0 => throw new FormatException("The GeoPackage has no feature table."),
                1 => tables[0],
                _ => throw new FormatException($"The GeoPackage has several feature tables ({string.Join(", ", tables)}): give the name of the one to read."),
            };
        }
        else
        {
            table = tables.Find(name => string.Equals(name, tableName, StringComparison.Ordinal))
                ?? tables.Find(name => string.Equals(name, tableName, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"The GeoPackage has no feature table named '{tableName}'; it has: {string.Join(", ", tables)}.", nameof(tableName));
        }

        var allowViews = options is not { AllowViews: false };
        var tableKind = GetObjectKind(connection, table);
        if (!allowViews)
        {
            switch (tableKind)
            {
                case ObjectKind.View:
                    throw new FormatException($"The feature table '{table}' is a view.");
                case ObjectKind.RTree or ObjectKind.VirtualTable:
                    throw new FormatException($"The feature table '{table}' is a virtual table, which can read a view.");
            }
        }

        CheckViews(connection, table, tableKind);
        if (GetObjectKind(connection, "gpkg_geometry_columns") is not ObjectKind.Table)
            throw new FormatException("The database is not a GeoPackage: it has no gpkg_geometry_columns table.");

        string geometryColumn;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT column_name FROM gpkg_geometry_columns WHERE table_name = $table";
            command.Parameters.AddWithValue("$table", table);
            geometryColumn = command.ExecuteScalar() as string ?? throw new FormatException($"The table '{table}' has no geometry column in gpkg_geometry_columns.");
        }

        var columns = new List<(string Name, string Type)>();
        string? primaryKey = null;
        var hasGeometryColumn = false;
        using (var command = connection.CreateCommand())
        {
            // Unlike table_info, table_xinfo returns the generated columns (2 for a virtual one, 3 for a stored one), and the hidden
            // columns of the virtual tables (1), which are not read
            command.CommandText = "SELECT name, type, pk FROM pragma_table_xinfo($table) WHERE hidden IN (0, 2, 3) ORDER BY cid";
            command.Parameters.AddWithValue("$table", table);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(0);
                if (SqliteNameComparer.Instance.Equals(name, geometryColumn))
                {
                    hasGeometryColumn = true;
                }
                else if (reader.GetInt64(2) == 1 && primaryKey is null)
                {
                    primaryKey = name;
                }
                else
                {
                    columns.Add((name, reader.GetString(1).ToUpperInvariant()));
                }
            }
        }

        if (!hasGeometryColumn)
            throw new FormatException($"The table '{table}' has no column '{geometryColumn}'.");

        // With a box, the start of the geometry is read on its own: the whole one is only copied when its envelope intersects the box
        var bounds = options?.Bounds;
        var header = bounds is null ? "NULL" : string.Create(CultureInfo.InvariantCulture, $"substr({Quote(geometryColumn)}, 1, {GeoPackageGeometry.EnvelopeEnd})");
        var select = "SELECT " + header + ", " + Quote(geometryColumn) + ", " + (primaryKey is null ? "NULL" : Quote(primaryKey)) + string.Concat(columns.Select(column => ", " + Quote(column.Name))) + " FROM " + Quote(table);
        var rtree = "rtree_" + table + "_" + geometryColumn;
        var query = connection.CreateCommand();
        if (bounds is { } box && primaryKey is not null && GetObjectKind(connection, rtree) is ObjectKind.RTree)
        {
            // The R-tree stores 32-bit floats, rounded outward: the features whose bounds intersect the box are kept, maybe a few more
            // The R-tree is searched once per interval of longitudes: it does not use a condition with an OR
            var searches = GetLongitudeIntervals(box).Select((interval, index) =>
            {
                var suffix = index.ToString(CultureInfo.InvariantCulture);
                query.Parameters.AddWithValue("$west" + suffix, interval.West);
                query.Parameters.AddWithValue("$east" + suffix, interval.East);
                return $"SELECT id FROM {Quote(rtree)} WHERE minx <= $east{suffix} AND maxx >= $west{suffix} AND miny <= $north AND maxy >= $south";
            });
            query.CommandText = select + $" WHERE {Quote(primaryKey)} IN ({string.Join(" UNION ", searches)})";
            query.Parameters.AddWithValue("$south", box.South);
            query.Parameters.AddWithValue("$north", box.North);
        }
        else
        {
            query.CommandText = select;
        }

        if (primaryKey is not null)
        {
            query.CommandText += " ORDER BY " + Quote(primaryKey);
        }

        return new GeoPackageTable(table, query, [.. columns], bounds);
    }

    /// <summary>Checks the views that a table reads, before SQLite expands them.</summary>
    /// <exception cref="FormatException">The query that reads the views is too large.</exception>
    private static void CheckViews(SqliteConnection connection, string table, ObjectKind? kind)
    {
        if (kind is ObjectKind.Table or ObjectKind.RTree)
            return;

        // Several views can have the same name: SQLite ignores the ones after the first when they have IF NOT EXISTS, and the
        // names that are not valid UTF-8 can be the same text in .NET
        var views = new Dictionary<string, List<string>>(SqliteNameComparer.Instance);
        var virtualTables = new HashSet<string>(SqliteNameComparer.Instance);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = SchemaQuery;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(1);
                var sql = reader.GetString(2);
                switch (GetObjectKind(reader.GetString(0), sql))
                {
                    case ObjectKind.View:
                        (CollectionsMarshal.GetValueRefOrAddDefault(views, name, out _) ??= []).Add(sql);
                        break;
                    case ObjectKind.VirtualTable:
                        virtualTables.Add(name);
                        break;
                }
            }
        }

        var analyzer = new GeoPackageViewAnalyzer(views, virtualTables);
        if (kind is ObjectKind.View)
        {
            analyzer.Check(table);
        }
        else
        {
            // The view that a virtual table reads is in its arguments, in a form that depends on its module: all the views are
            // checked. A table that is not in the schema can be one of SQLite that reads the views, such as pragma_table_list.
            analyzer.CheckAll();
        }
    }

    // A box that crosses the 180th meridian has an interval on each side, and one that ends on it also touches its other side
    private static (double West, double East)[] GetLongitudeIntervals(GeoBounds bounds)
    {
        if (bounds.CrossesAntimeridian())
            return [(bounds.West, 180), (-180, bounds.East)];

        if (bounds.East == 180)
            return [(bounds.West, bounds.East), (-180, -180)];

        if (bounds.West == -180)
            return [(bounds.West, bounds.East), (180, 180)];

        return [(bounds.West, bounds.East)];
    }

    // SQLite stores a value as an integer, a real, a text or a blob: the declared type of the column gives its .NET type
    public static object ReadValue(object value, string type)
    {
        switch (value)
        {
            case long integer:
                return type switch
                {
                    "BOOLEAN" => integer != 0,
                    "TINYINT" when integer is >= sbyte.MinValue and <= sbyte.MaxValue => (sbyte)integer,
                    "SMALLINT" when integer is >= short.MinValue and <= short.MaxValue => (short)integer,
                    "MEDIUMINT" when integer is >= int.MinValue and <= int.MaxValue => (int)integer,
                    "FLOAT" => (float)integer,
                    "DOUBLE" or "REAL" => (double)integer,
                    _ => integer,
                };

            case double real:
                // Each value is boxed on its own: the type of "condition ? (float)real : real" is double
                return type is "FLOAT" ? (object)(float)real : real;

            case string text when type is "DATE":
                return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : text;

            case string text when type is "DATETIME":
                return DateTimeOffset.TryParseExact(text, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : text;

            default:
                return value;
        }
    }

    /// <summary>Gets the kind of a table or a view, or <see langword="null"/> when there is none. SQLite ignores the case of the names.</summary>
    private static ObjectKind? GetObjectKind(SqliteConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = SchemaQuery + " AND format('%s', name) = $name COLLATE NOCASE";
        command.Parameters.AddWithValue("$name", name);
        using var reader = command.ExecuteReader();
        ObjectKind? result = null;
        while (reader.Read())
        {
            // SQLite ignores some of the rows that have the same name: when their kinds are not the same, the object can read any view
            var kind = GetObjectKind(reader.GetString(0), reader.GetString(2));
            result = result is null || result == kind ? kind : ObjectKind.VirtualTable;
        }

        return result;
    }

    private static ObjectKind GetObjectKind(string type, string sql)
    {
        if (type.Equals("view", StringComparison.OrdinalIgnoreCase))
            return ObjectKind.View;

        if (!GeoPackageViewAnalyzer.IsVirtualTable(sql, out var module))
            return ObjectKind.Table;

        return module?.ToUpperInvariant() is "RTREE" or "RTREE_I32" ? ObjectKind.RTree : ObjectKind.VirtualTable;
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private enum ObjectKind
    {
        Table,
        View,
        RTree,
        VirtualTable,
    }
}
