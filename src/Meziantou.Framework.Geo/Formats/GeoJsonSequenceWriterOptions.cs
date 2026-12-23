namespace Meziantou.Framework.Geo;

/// <summary>The options of the writer of GeoJSON sequences, <see cref="GeoJsonSequence"/>.</summary>
public sealed class GeoJsonSequenceWriterOptions
{
    /// <summary>
    /// Gets or sets a value that indicates whether each feature is only followed by a line feed, as newline-delimited GeoJSON
    /// (GeoJSONL, NDJSON), instead of also being preceded by a record separator, as RFC 8142 requires. The default is
    /// <see langword="false"/>.
    /// </summary>
    public bool NewlineDelimited { get; set; }

    /// <summary>Gets or sets a value that indicates whether the features and the geometries get a <c>bbox</c> member. The default is <see langword="false"/>.</summary>
    /// <remarks>The box has the lowest and highest altitudes too when a position has an altitude.</remarks>
    public bool WriteBoundingBoxes { get; set; }

    /// <summary>
    /// Gets or sets a value that indicates whether the rings of the polygons are turned to follow the right-hand rule of
    /// RFC 7946: the exterior rings counterclockwise and the holes clockwise. The default is <see langword="false"/>: the
    /// rings keep their direction. See <see cref="GeoJsonWriterOptions.FollowRightHandRule"/>.
    /// </summary>
    public bool FollowRightHandRule { get; set; }
}
