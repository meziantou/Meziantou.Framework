using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.GeoPackageFuzz;

/// <summary>Generates views that read each other, subqueries and common table expressions. Each one has the columns a, b and geom.</summary>
internal ref struct ViewSchemaGenerator
{
    private const int MaxQueryDepth = 12;
    private const int MaxExpressionDepth = 4;

    private readonly StringBuilder _sql = new();
    private readonly List<string> _aliases = [];
    private readonly List<string> _commonTables = [];
    private ReadOnlySpan<byte> _data;
    private int _viewCount;
    private int _aliasCount;

    private ViewSchemaGenerator(ReadOnlySpan<byte> data) => _data = data;

    public static string Generate(ReadOnlySpan<byte> data)
    {
        var generator = new ViewSchemaGenerator(data);
        generator.GenerateSchema();
        return generator._sql.ToString();
    }

    private void GenerateSchema()
    {
        _sql.Append("CREATE TABLE t(a INTEGER PRIMARY KEY, b TEXT, geom BLOB);\n");
        while (!_data.IsEmpty && _viewCount < 60)
        {
            _commonTables.Clear();
            _sql.Append(CultureInfo.InvariantCulture, $"CREATE VIEW v{_viewCount} AS ");

            // Many views with the same query, as a chain needs
            var copies = Choose(4) is 0 ? 1 + Choose(30) : 1;
            var start = _sql.Length;
            WriteQuery(depth: 0);
            var query = _sql.ToString(start, _sql.Length - start);
            _sql.Append(";\n");
            _viewCount++;
            for (var i = 1; i < copies && _viewCount < 60; i++)
            {
                _sql.Append(CultureInfo.InvariantCulture, $"CREATE VIEW v{_viewCount} AS {query.Replace(string.Create(CultureInfo.InvariantCulture, $"v{_viewCount - i - 1} "), string.Create(CultureInfo.InvariantCulture, $"v{_viewCount - 1} "), StringComparison.Ordinal)};\n");
                _viewCount++;
            }
        }

        _sql.Append(CultureInfo.InvariantCulture, $"CREATE VIEW layer AS SELECT * FROM {(_viewCount is 0 ? "t" : string.Create(CultureInfo.InvariantCulture, $"v{_viewCount - 1}"))};");
        WriteSchemaChange();
    }

    // Changes the row of a view, in a way that SQLite accepts: it still reads the same view
    private void WriteSchemaChange()
    {
        var name = _viewCount is 0 || Choose(4) is 0 ? "layer" : string.Create(CultureInfo.InvariantCulture, $"v{Choose(_viewCount)}");
        var change = Choose(8) switch
        {
            0 => "UPDATE sqlite_master SET type = 'View'",
            1 => "UPDATE sqlite_master SET type = CAST(type AS BLOB)",
            2 => "UPDATE sqlite_master SET type = type || char(0) || 'x'",
            3 => "UPDATE sqlite_master SET name = CAST(name AS BLOB)",
            4 => "UPDATE sqlite_master SET name = upper(name) || char(0)",
            5 => "UPDATE sqlite_master SET sql = replace(sql, 'FROM ', 'FROM ' || char(65279))",
            6 => $"INSERT INTO sqlite_master SELECT type, name, tbl_name, rootpage, 'CREATE VIEW IF NOT EXISTS {name} AS SELECT 1 AS a, 2 AS b, NULL AS geom' FROM sqlite_master",
            _ => null,
        };
        if (change is not null)
        {
            _sql.Append(CultureInfo.InvariantCulture, $"\nPRAGMA writable_schema = ON; {change} WHERE name = '{name}';");
        }
    }

    private int Choose(int count) => FuzzReader.ReadByte(ref _data) % count;

    private void WriteQuery(int depth)
    {
        var commonTableCount = _commonTables.Count;
        if (Choose(6) is 0 && depth < MaxQueryDepth)
        {
            var separator = "WITH ";
            for (var count = 1 + Choose(3); count > 0; count--)
            {
                var name = string.Create(CultureInfo.InvariantCulture, $"c{_aliasCount++}");
                _sql.Append(separator).Append(name).Append(Choose(3) switch { 0 => " AS MATERIALIZED (", 1 => " AS NOT MATERIALIZED (", _ => " AS (" });
                WriteQuery(depth + 1);
                _sql.Append(')');
                separator = ", ";
                _commonTables.Add(name);
            }

            _sql.Append(' ');
        }

        for (var parts = Choose(6) is 0 ? 2 : 1; parts > 0; parts--)
        {
            WriteSelect(depth);
            if (parts > 1)
            {
                _sql.Append(Choose(4) is 0 ? " UNION " : " UNION ALL ");
            }
        }

        _commonTables.RemoveRange(commonTableCount, _commonTables.Count - commonTableCount);
    }

    private void WriteSelect(int depth)
    {
        // The columns are written before the tables that they use, whose number is chosen first
        var aliasStart = _aliases.Count;
        var sourceCount = Choose(5) is 0 ? 2 : 1;
        for (var i = 0; i < sourceCount; i++)
        {
            _aliases.Add(string.Create(CultureInfo.InvariantCulture, $"s{_aliasCount++}"));
        }

        _sql.Append("SELECT ");
        switch (Choose(8))
        {
            case 0:
                _sql.Append(_aliases[aliasStart]).Append(".*");
                break;
            default:
                WriteExpression(depth, 0);
                _sql.Append(" AS a, ");
                WriteExpression(depth, 0);
                _sql.Append(Choose(2) is 0 ? " AS b, " : " b, ").Append(_aliases[aliasStart]).Append(".geom");
                break;
        }

        for (var i = 0; i < sourceCount; i++)
        {
            _sql.Append(i is 0 ? " FROM " : Choose(4) switch { 0 => ", ", 1 => " LEFT JOIN ", 2 => " NATURAL JOIN ", _ => " JOIN " });

            // The tables cannot use the columns of each other
            var aliases = _aliases.GetRange(aliasStart, sourceCount);
            _aliases.RemoveRange(aliasStart, sourceCount);
            WriteSource(depth);
            _aliases.AddRange(aliases);
            _sql.Append(Choose(2) is 0 ? "AS " : "").Append(aliases[i]);
        }

        if (Choose(4) is 0)
        {
            _sql.Append(" WHERE ");
            WriteExpression(depth, 0);
        }

        if (depth is 0 && Choose(8) is 0)
        {
            _sql.Append(" GROUP BY 1, 2");
        }

        _aliases.RemoveRange(aliasStart, sourceCount);
    }

    private void WriteSource(int depth)
    {
        switch (Choose(8))
        {
            case <= 2 when _viewCount > 0:
                _sql.Append(CultureInfo.InvariantCulture, $"v{_viewCount - 1} ");
                break;
            case 3 when _viewCount > 0:
                _sql.Append(CultureInfo.InvariantCulture, $"main.v{Choose(_viewCount)} ");
                break;
            case 4 when _commonTables.Count > 0:
                _sql.Append(_commonTables[Choose(_commonTables.Count)]).Append(' ');
                break;
            case 5 or 6 when depth < MaxQueryDepth:
                _sql.Append('(');
                WriteQuery(depth + 1);
                _sql.Append(") ");
                break;
            default:
                _sql.Append("t ");
                break;
        }
    }

    private void WriteExpression(int depth, int expressionDepth)
    {
        switch (expressionDepth >= MaxExpressionDepth || _data.IsEmpty ? 0 : Choose(16))
        {
            case <= 6:
                WriteColumn();
                break;
            case 7 or 8:
                WriteOperation("(", " + ", ")");
                break;
            case 9:
                WriteOperation("(", Choose(2) is 0 ? " AND " : " || ", ")");
                break;
            case 10:
                WriteOperation("CASE WHEN ", " > 1 THEN ", " ELSE 2 END");
                break;
            case 11:
                WriteOperation("coalesce(", ", ", ")");
                break;
            case 12:
                WriteOperation("(", " IS DISTINCT FROM ", ")");
                break;
            case 13:
                _sql.Append("(-");
                WriteExpression(depth, expressionDepth + 1);
                _sql.Append(')');
                break;
            case 14 when depth < MaxQueryDepth:
                _sql.Append("(SELECT ");
                WriteExpression(depth, expressionDepth + 1);
                _sql.Append(" FROM ");
                WriteSource(depth + 1);
                _sql.Append(CultureInfo.InvariantCulture, $"q{_aliasCount++})");
                break;
            case 15 when _viewCount > 0:
                _sql.Append("((");
                WriteColumn();
                _sql.Append(", ");
                WriteColumn();
                _sql.Append(CultureInfo.InvariantCulture, $", 1) IN v{_viewCount - 1} )");
                break;
            default:
                _sql.Append(1);
                break;
        }
    }

    private void WriteOperation(string start, string separator, string end)
    {
        _sql.Append(start);
        var expressionDepth = 1 + Choose(MaxExpressionDepth);
        WriteExpression(MaxQueryDepth, expressionDepth);
        _sql.Append(separator);
        WriteExpression(MaxQueryDepth, expressionDepth);
        _sql.Append(end);
    }

    // A column of the tables of the query, or of a query that contains it
    private void WriteColumn()
    {
        var alias = _aliases[^(1 + (Choose(4) is 0 ? Choose(_aliases.Count) : 0))];
        _sql.Append(alias).Append(Choose(4) is 0 ? ".b" : ".a");
    }
}
