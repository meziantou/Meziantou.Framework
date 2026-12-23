namespace Meziantou.Framework.Geo.Internals;

/// <summary>Closes and turns the rings of the polygons for the writers of the formats. A ring of a <see cref="GeoPolygon"/> can be open, but not one of the formats.</summary>
internal static class GeoRings
{
    /// <summary>
    /// Gets a value that indicates whether the last position of a ring is the first one. Their measures and their times are
    /// not compared: a measure along the ring is normally different at its end.
    /// </summary>
    public static bool IsClosed(ReadOnlySpan<GeoPosition> ring)
    {
        if (ring.IsEmpty)
            return true;

        ref readonly var first = ref ring[0];
        ref readonly var last = ref ring[^1];
        return first.Longitude == last.Longitude && first.Latitude == last.Latitude && first.Altitude == last.Altitude;
    }

    /// <summary>Gets a ring that ends at its first position: the same array when it already does.</summary>
    public static GeoPosition[] Close(GeoPosition[] ring) => IsClosed(ring) ? ring : [.. ring, ring[0]];

    /// <summary>Gets a ring that turns in the given direction, seen from above: the same array when it already does, or when it has no area.</summary>
    /// <param name="ring">The closed ring.</param>
    /// <param name="counterClockwise">Whether the ring must be counterclockwise.</param>
    public static GeoPosition[] Orient(GeoPosition[] ring, bool counterClockwise)
    {
        var area = AntimeridianOperations.GetSignedArea(ring);
        if (counterClockwise ? !(area < 0) : !(area > 0))
            return ring;

        var result = (GeoPosition[])ring.Clone();
        Array.Reverse(result);
        return result;
    }
}
