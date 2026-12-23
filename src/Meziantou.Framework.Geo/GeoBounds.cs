using System.Runtime.InteropServices;
using Meziantou.Framework.Geo.Internals;

namespace Meziantou.Framework.Geo;

/// <summary>
/// A box of longitudes and latitudes, in degrees. A box that crosses the 180th meridian has its west side east of its
/// east side, as RFC 7946 allows: <c>new GeoBounds(177, -21, -178, -12)</c> goes from the longitude 177 to 180, then
/// from -180 to -178.
/// </summary>
/// <param name="West">The westernmost longitude.</param>
/// <param name="South">The smallest latitude.</param>
/// <param name="East">The easternmost longitude. It is smaller than <paramref name="West"/> when the box crosses the 180th meridian.</param>
/// <param name="North">The largest latitude.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct GeoBounds(double West, double South, double East, double North)
{
    /// <summary>Gets a value that indicates whether the box crosses the 180th meridian: its west side is east of its east side.</summary>
    /// <returns><see langword="true"/> when the box crosses the 180th meridian; otherwise, <see langword="false"/>.</returns>
    /// <remarks>It is a method, not a property, so that <see cref="ToString()"/> shows the four sides only.</remarks>
    public bool CrossesAntimeridian() => West > East;

    /// <summary>Gets a value that indicates whether a position is in the box, edges included. The altitude is ignored, and the longitudes 180 and -180 are the same meridian.</summary>
    /// <param name="position">The position.</param>
    /// <returns><see langword="true"/> when the position is in the box; otherwise, <see langword="false"/>.</returns>
    public bool Contains(GeoPosition position)
    {
        if (!(position.Latitude >= South && position.Latitude <= North))
            return false;

        if (CrossesAntimeridian())
            return position.Longitude >= West || position.Longitude <= East;

        return (position.Longitude >= West && position.Longitude <= East) || (Math.Abs(position.Longitude) == 180 && TouchesAntimeridian());
    }

    /// <summary>Gets a value that indicates whether this box and another one have a part in common, edges included. The longitudes 180 and -180 are the same meridian.</summary>
    /// <param name="other">The other box.</param>
    /// <returns><see langword="true"/> when the boxes intersect; otherwise, <see langword="false"/>.</returns>
    public bool Intersects(GeoBounds other)
    {
        if (!(other.South <= North && other.North >= South))
            return false;

        if (TouchesAntimeridian() && other.TouchesAntimeridian())
            return true;

        return CrossesAntimeridian()
            ? other.IntersectsLongitudes(West, 180) || other.IntersectsLongitudes(-180, East)
            : other.IntersectsLongitudes(West, East);
    }

    /// <summary>Gets the smallest box that contains this box and another one.</summary>
    /// <param name="other">The other box.</param>
    /// <returns>
    /// The box that contains both boxes. When neither box crosses the 180th meridian, the result does not cross it either:
    /// it goes from the westernmost to the easternmost side. Otherwise, the result is the shortest box that contains both,
    /// and it can cross the 180th meridian.
    /// </returns>
    public GeoBounds Union(GeoBounds other)
    {
        if (this == other)
            return this;

        if (!CrossesAntimeridian() && !other.CrossesAntimeridian())
            return new(Math.Min(West, other.West), Math.Min(South, other.South), Math.Max(East, other.East), Math.Max(North, other.North));

        var longitudes = new LongitudeRange();
        longitudes.AddSides(West, East);
        longitudes.AddSides(other.West, other.East);
        var (west, east) = longitudes.GetRange();
        return new(west, Math.Min(South, other.South), east, Math.Max(North, other.North));
    }

    /// <summary>Gets the smallest box that contains positions.</summary>
    /// <param name="positions">The positions.</param>
    /// <returns>The box, or <see langword="null"/> when there is no position. It does not cross the 180th meridian.</returns>
    public static GeoBounds? FromPositions(IEnumerable<GeoPosition> positions)
    {
        ArgumentNullException.ThrowIfNull(positions);
        var (west, south, east, north) = (double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
        foreach (var position in positions)
        {
            west = Math.Min(west, position.Longitude);
            south = Math.Min(south, position.Latitude);
            east = Math.Max(east, position.Longitude);
            north = Math.Max(north, position.Latitude);
        }

        if (west > east)
            return null;

        return new GeoBounds(west, south, east, north);
    }

    /// <summary>
    /// Gets a value that indicates whether the box contains the 180th meridian, whose longitude is both 180 and -180. The
    /// boxes that go past these longitudes, such as the ones of projected coordinates, are not on the globe.
    /// </summary>
    internal bool TouchesAntimeridian() => CrossesAntimeridian()
        ? West <= 180 && East >= -180
        : West >= -180 && East <= 180 && (West == -180 || East == 180);

    /// <summary>Gets a value that indicates whether the box has a longitude of an interval that does not cross the 180th meridian.</summary>
    private bool IntersectsLongitudes(double west, double east) => CrossesAntimeridian()
        ? (West <= east && west <= 180) || (east >= -180 && East >= west)
        : West <= east && East >= west;
}
