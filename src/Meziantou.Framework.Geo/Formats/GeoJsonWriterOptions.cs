namespace Meziantou.Framework.Geo;

/// <summary>The options of the GeoJSON writer, <see cref="GeoJson"/>.</summary>
public sealed class GeoJsonWriterOptions
{
    /// <summary>Gets or sets a value that indicates whether the JSON is indented. The default is <see langword="false"/>.</summary>
    public bool Indented { get; set; }

    /// <summary>Gets or sets a value that indicates whether the collection, the features and the geometries get a <c>bbox</c> member. The default is <see langword="false"/>.</summary>
    /// <remarks>The box has the lowest and highest altitudes too when a position has an altitude.</remarks>
    public bool WriteBoundingBoxes { get; set; }

    /// <summary>
    /// Gets or sets a value that indicates whether the rings of the polygons are turned to follow the right-hand rule of
    /// RFC 7946: the exterior rings counterclockwise and the holes clockwise. The default is <see langword="false"/>: the
    /// rings keep their direction, so the positions are read back in the same order.
    /// </summary>
    /// <remarks>
    /// The RFC asks the readers to accept both directions, but some tools take a ring in the other direction for the rest of
    /// the world. The rings of a shapefile have the opposite direction: set it to convert a shapefile to GeoJSON.
    /// </remarks>
    public bool FollowRightHandRule { get; set; }
}
