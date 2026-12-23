using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>The query of the features of a table, and how to read its rows.</summary>
internal sealed class GeoPackageTable(string name, SqliteCommand command, (string Name, string Type)[] columns, GeoBounds? bounds)
{
    public string Name => name;

    public SqliteCommand Command => command;

    /// <summary>Reads the feature of the current row: the start of the geometry (with a box only), the geometry, the primary key, then the properties.</summary>
    /// <returns>The feature, or <see langword="null"/> when the bounds of its geometry do not intersect the box of the query.</returns>
    public GeoFeature? ReadFeature(SqliteDataReader reader)
    {
        if (bounds is { } searched && reader.GetValue(0) is byte[] header && GeoPackageGeometry.TryReadEnvelope(header, out var envelope) && !searched.Intersects(envelope))
            return null;

        var geometry = reader.GetValue(1) switch
        {
            DBNull => null,
            byte[] bytes => GeoPackageGeometry.Read(bytes),
            _ => throw new FormatException($"A geometry of the table '{name}' is not a blob."),
        };

        // Bounds of NaN, from a position of NaN coordinates, do not intersect the box
        if (bounds is { } box && (geometry?.GetBounds() is not { } geometryBounds || !box.Intersects(geometryBounds)))
            return null;

        var id = reader.IsDBNull(2) ? null : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture);
        var properties = new Dictionary<string, object?>(columns.Length, StringComparer.Ordinal);
        for (var i = 0; i < columns.Length; i++)
        {
            if (!reader.IsDBNull(i + 3))
            {
                properties[columns[i].Name] = GeoPackageReader.ReadValue(reader.GetValue(i + 3), columns[i].Type);
            }
        }

        return new GeoFeature(geometry, properties, id);
    }
}
