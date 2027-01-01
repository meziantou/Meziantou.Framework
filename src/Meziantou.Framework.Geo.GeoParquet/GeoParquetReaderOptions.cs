namespace Meziantou.Framework.Geo;

/// <summary>The options of the GeoParquet reader, <see cref="GeoParquet"/>.</summary>
public sealed class GeoParquetReaderOptions
{
    /// <summary>
    /// Gets or sets a box to read only the features whose bounds intersect it, or <see langword="null"/> to read every
    /// feature. The default is <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The bounds of a geometry depend on the <c>edges</c> of its column in the metadata of the file. The <c>planar</c> ones,
    /// the default, are straight lines in degrees: see <see cref="GeoEdgeType.Planar"/>. The <c>spherical</c> ones are the
    /// shortest great-circle arcs, see <see cref="GeoEdgeType.Geodesic"/>: they can enter a box that has none of their ends,
    /// and cross the 180th meridian. With a box, another value throws a <see cref="FormatException"/>. A geometry that has a
    /// position out of the globe, such as projected coordinates, always has planar edges.
    /// </para>
    /// <para>
    /// When the file has a bbox covering column (GeoParquet 1.1) with statistics, the row groups outside of the box are
    /// not read. The box can cross the 180th meridian. The bbox of a geometry can cross it too, with its <c>xmin</c> greater
    /// than its <c>xmax</c>: the reader takes it into account when it is narrower than 180 degrees. The features are kept
    /// whole: use <see cref="GeoGeometry.Clip(GeoBounds)"/> to cut them to the box.
    /// </para>
    /// </remarks>
    public GeoBounds? Bounds { get; set; }

    /// <summary>
    /// Gets or sets the name of the geometry column to read, or <see langword="null"/> to read the primary column of the
    /// file. The default is <see langword="null"/>.
    /// </summary>
    /// <remarks>The other geometry columns of the file are not read.</remarks>
    public string? GeometryColumn { get; set; }
}
