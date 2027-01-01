using System.Runtime.CompilerServices;
using Meziantou.Framework.Geo.Internals.Parquet;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>
/// Reads the features of a GeoParquet file one row group at a time: the geometry column (WKB) and the top-level columns
/// of the row group are read, the features are returned, then the next row group is read.
/// </summary>
internal static class GeoParquetReader
{
    // The value of an empty geometry, which gives a feature without geometry
    private static readonly object EmptyGeometry = new();

    public static async IAsyncEnumerable<GeoFeature> ReadAsync(Stream stream, GeoParquetReaderOptions? options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ParquetFile file;
        try
        {
            file = await ParquetFile.OpenAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        catch (OverflowException ex)
        {
            throw new FormatException("The metadata of the Parquet file is not valid: " + ex.Message, ex);
        }

        var bounds = options?.Bounds;
        var metadata = GeoParquetMetadata.Read(file.KeyValueMetadata, options?.GeometryColumn, readEdges: bounds is not null);
        var columns = file.Columns;
        var geometryColumn = Array.FindIndex(columns, column => column.Path.Length == 1 && column.Name == metadata.GeometryColumn);
        if (geometryColumn < 0)
            throw new FormatException($"The GeoParquet file has no column '{metadata.GeometryColumn}'.");

        if (!columns[geometryColumn].IsBinary)
            throw new FormatException($"The geometry column '{metadata.GeometryColumn}' of the GeoParquet file is not a binary column.");

        // The properties are the top-level columns that are not repeated and not geometry columns; the columns of a
        // structure, a list or a map, such as the bbox covering, are not read
        var coveringColumn = metadata.Covering?.Column;
        var propertyColumns = Enumerable.Range(0, columns.Length)
            .Where(i => !metadata.GeometryColumns.Contains(columns[i].Name) && columns[i].Path.Length == 1 && columns[i].MaxRepetitionLevel == 0 && columns[i].Name != coveringColumn)
            .ToArray();
        var covering = metadata.Covering is { } c ? GetCoveringColumns(columns, c) : null;
        ParquetBytesConverter convertGeometry = bounds is null ? ReadGeometry : metadata.EdgeType is GeoEdgeType.Geodesic ? ReadGeodesicBoundedGeometry : ReadBoundedGeometry;

        ParquetColumnReader? geometryReader = null;
        ParquetColumnReader[]? propertyReaders = null;
        for (var rowGroup = 0; rowGroup < file.RowGroupCount; rowGroup++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowCount = file.GetRowCount(rowGroup);
            if (rowCount is 0 || (bounds is { } box && covering is { } coveringColumns && !MayIntersect(file, rowGroup, coveringColumns, box)))
                continue;

            // The columns of the previous row group are released before the ones of this one are read
            geometryReader = null;
            propertyReaders = null;
            var budget = file.CreatePageBudget();

            // The properties are read for the first feature that is in the box: they are not read when there is none
            geometryReader = await file.OpenColumnAsync(rowGroup, geometryColumn, budget, convertGeometry, cancellationToken).ConfigureAwait(false);
            var skippedRows = 0;
            for (var row = 0; row < rowCount; row++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var value = geometryReader.Read(cancellationToken);
                var boundedGeometry = value as BoundedGeometry;
                if (bounds is { } filter && (boundedGeometry?.Bounds is not { } geometryBounds || !filter.Intersects(geometryBounds)))
                {
                    skippedRows++;
                    continue;
                }

                if (propertyReaders is null)
                {
                    propertyReaders = new ParquetColumnReader[propertyColumns.Length];
                    for (var j = 0; j < propertyReaders.Length; j++)
                    {
                        propertyReaders[j] = await file.OpenColumnAsync(rowGroup, propertyColumns[j], budget, convertBytes: null, cancellationToken).ConfigureAwait(false);
                    }
                }

                var properties = new Dictionary<string, object?>(propertyReaders.Length, StringComparer.Ordinal);
                foreach (var reader in propertyReaders)
                {
                    reader.Skip(skippedRows, cancellationToken);
                    if (reader.Read(cancellationToken) is { } property)
                    {
                        properties[reader.Column.Name] = property;
                    }
                }

                skippedRows = 0;
                yield return new GeoFeature(boundedGeometry?.Geometry ?? value as GeoGeometry, properties);
            }
        }
    }

    // The rows that use the same value of a dictionary share its bounds: they are computed once, whatever the number of rows
    private static object ReadBoundedGeometry(ReadOnlySpan<byte> wkb) =>
        ReadGeometry(wkb) is GeoGeometry geometry ? new BoundedGeometry(geometry, geometry.GetBounds()) : EmptyGeometry;

    // There is no great-circle arc to a position that is not on the globe, such as projected or not finite coordinates: the
    // bounds of its geometry are the planar ones. The longitudes past 180 or -180 go around the world.
    private static object ReadGeodesicBoundedGeometry(ReadOnlySpan<byte> wkb)
    {
        if (ReadGeometry(wkb) is not GeoGeometry geometry)
            return EmptyGeometry;

        var edgeType = geometry.GetPositions().All(IsOnGlobe) ? GeoEdgeType.Geodesic : GeoEdgeType.Planar;
        return new BoundedGeometry(geometry, geometry.GetBounds(edgeType));

        static bool IsOnGlobe(GeoPosition position) => double.IsFinite(position.Longitude) && position.Latitude is >= -90 and <= 90;
    }

    // An empty geometry, such as POINT EMPTY (NaN coordinates) or POLYGON EMPTY, gives a feature without geometry
    private static object ReadGeometry(ReadOnlySpan<byte> wkb)
    {
        var geometry = WellKnownBinary.Read(wkb);

        // GetPositions allocates a list for a point, the most common geometry
        var hasFinitePosition = geometry is GeoPoint point ? IsFinite(point.Position) : geometry.GetPositions().Any(IsFinite);
        return hasFinitePosition ? geometry : EmptyGeometry;

        static bool IsFinite(GeoPosition position) => double.IsFinite(position.Longitude) && double.IsFinite(position.Latitude);
    }

    /// <summary>
    /// Gets a value that indicates whether a row group may have geometries in a box: <see langword="false"/> only when
    /// the statistics of the bbox covering show that <see cref="GeoBounds.Intersects"/> is <see langword="false"/> for the
    /// bounds of every geometry.
    /// </summary>
    private static bool MayIntersect(ParquetFile file, int rowGroup, (int XMin, int YMin, int XMax, int YMax) covering, GeoBounds box)
    {
        var south = file.GetStatistics(rowGroup, covering.YMin).Min ?? double.NegativeInfinity;
        var north = file.GetStatistics(rowGroup, covering.YMax).Max ?? double.PositiveInfinity;
        if (south > box.North || north < box.South)
            return false;

        if (file.GetStatistics(rowGroup, covering.XMin) is not ({ } smallestXMin, { } largestXMin) || file.GetStatistics(rowGroup, covering.XMax) is not ({ } smallestXMax, { } largestXMax))
            return true;

        // The bbox of a geometry that crosses the 180th meridian can have its xmin greater than its xmax, and the statistics
        // then do not give the extent of the longitudes. The first two comparisons find such a bbox whatever its width. When
        // the other rows hide it from them, the third one finds a bbox narrower than 180 degrees, whose xmin is at least 180
        // degrees east of its xmax. Reading every row group whose largest xmin is greater than its smallest xmax would find
        // the wider ones too, but that is every row group with two geometries apart from each other.
        if (smallestXMax < smallestXMin || largestXMin > largestXMax || largestXMin - smallestXMax >= 180)
            return true;

        // The longitudes 180 and -180 are the same meridian. The row group can have a geometry on it and others past it, such
        // as the ones of projected coordinates, so the box of the statistics does not tell whether a geometry touches it.
        var extent = new GeoBounds(smallestXMin, south, largestXMax, north);
        return box.Intersects(extent) || ((IsOn(180) || IsOn(-180)) && (box.Contains(new GeoPosition(180, box.South)) || box.Contains(new GeoPosition(-180, box.South))));

        bool IsOn(double longitude) => extent.West <= longitude && extent.East >= longitude;
    }

    private static (int XMin, int YMin, int XMax, int YMax)? GetCoveringColumns(ParquetColumn[] columns, GeoParquetCovering covering)
    {
        var xmin = Find(covering.XMin);
        var ymin = Find(covering.YMin);
        var xmax = Find(covering.XMax);
        var ymax = Find(covering.YMax);
        return xmin < 0 || ymin < 0 || xmax < 0 || ymax < 0 ? null : (xmin, ymin, xmax, ymax);

        int Find(string[] path) => Array.FindIndex(columns, column => column.Path.AsSpan().SequenceEqual(path));
    }

    private sealed record BoundedGeometry(GeoGeometry Geometry, GeoBounds? Bounds);
}
