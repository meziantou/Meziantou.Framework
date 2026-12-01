using System.Collections.ObjectModel;
using Meziantou.Framework.Geo.Internals;

namespace Meziantou.Framework.Geo;

/// <summary>A list of features, such as the countries of a map, as the readers return it and the writers take it.</summary>
public sealed class GeoFeatureCollection : Collection<GeoFeature>
{
    /// <summary>Initializes a new instance of the <see cref="GeoFeatureCollection"/> class that is empty.</summary>
    public GeoFeatureCollection()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="GeoFeatureCollection"/> class that contains features.</summary>
    /// <param name="features">The features.</param>
    public GeoFeatureCollection(IEnumerable<GeoFeature> features)
        : base([.. features ?? throw new ArgumentNullException(nameof(features))])
    {
    }

    /// <summary>Gets or sets the name of the collection, such as the name of a KML document or of a TopoJSON object, or <see langword="null"/>.</summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets the properties of the collection, such as the author of a GPX document. Each format documents the ones it reads;
    /// only GPX writes them.
    /// </summary>
    public IDictionary<string, object?> Properties { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>
    /// Gets or sets the coordinate reference system of the positions, such as the one of the <c>.prj</c> file of a shapefile,
    /// or <see langword="null"/> when it is not known: the positions are then expected to be longitudes and latitudes of WGS 84.
    /// </summary>
    /// <remarks>Only the writer of shapefiles uses it, to write longitudes and latitudes of WGS 84 with its <c>.prj</c> file. For the other writers, convert the positions with <see cref="GeoGeometry.Transform(CoordinateReferenceSystem, CoordinateReferenceSystem)"/> before writing them.</remarks>
    public CoordinateReferenceSystem? CoordinateReferenceSystem { get; set; }

    /// <summary>Gets the smallest box that contains the geometries of the features.</summary>
    /// <returns>The box, or <see langword="null"/> when no feature has a position.</returns>
    public GeoBounds? GetBounds() => GeoPositionSpans.GetBounds(this);

    /// <summary>Gets the smallest box that contains the geometries of the features, whose edges are drawn as an edge type says.</summary>
    /// <param name="edgeType">How the edges are drawn. See <see cref="GeoGeometry.GetBounds(GeoEdgeType)"/>.</param>
    /// <returns>The box, or <see langword="null"/> when no feature has a position. With <see cref="GeoEdgeType.Geodesic"/>, it can cross the 180th meridian.</returns>
    public GeoBounds? GetBounds(GeoEdgeType edgeType) => edgeType switch
    {
        GeoEdgeType.Planar => GetBounds(),
        GeoEdgeType.Geodesic => SphericalGeometry.GetBounds(this.Select(feature => feature.Geometry).OfType<GeoGeometry>()),
        _ => throw new ArgumentOutOfRangeException(nameof(edgeType), edgeType, message: null),
    };

    /// <inheritdoc />
    protected override void InsertItem(int index, GeoFeature item)
    {
        ArgumentNullException.ThrowIfNull(item);
        base.InsertItem(index, item);
    }

    /// <inheritdoc />
    protected override void SetItem(int index, GeoFeature item)
    {
        ArgumentNullException.ThrowIfNull(item);
        base.SetItem(index, item);
    }
}
