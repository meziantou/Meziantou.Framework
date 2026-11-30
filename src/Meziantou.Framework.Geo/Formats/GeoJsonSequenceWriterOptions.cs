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
    public bool WriteBoundingBoxes { get; set; }
}
