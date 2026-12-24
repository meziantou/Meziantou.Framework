namespace Meziantou.Framework.Charts;

/// <summary>
/// Turns the globe under a projection, so that a region that crosses the 180th meridian is drawn in one piece: the map is
/// centered on a longitude, and cut along the opposite meridian instead of the one of the projection.
/// </summary>
internal sealed class RecenteredProjection : GeoProjection
{
    // The edges of the map are drawn just inside the ones of the projection, in degrees: a longitude that is rounded past an
    // edge would be drawn on the other side of the map
    private const double EdgeMargin = 1e-9;

    private readonly GeoProjection _projection;
    private readonly double _first;
    private readonly double _last;

    public RecenteredProjection(GeoProjection projection, double centerLongitude)
    {
        _projection = projection;
        CenterLongitude = centerLongitude;
        _first = centerLongitude - 180;
        _last = centerLongitude + 180;
        IsCut = !JoinsEdges(projection);
    }

    public override double MaxLatitude => _projection.MaxLatitude;

    public override double CenterLongitude { get; }

    public override bool HasStraightMeridians => _projection.HasStraightMeridians;

    public override bool HasStraightParallels => _projection.HasStraightParallels;

    /// <summary>
    /// Gets a value that indicates whether the map has two edges, the west and the east sides of the meridian it is cut
    /// along. The map of a pole has none: it already draws every region in one piece, and it is not turned.
    /// </summary>
    public bool IsCut { get; }

    /// <summary>
    /// Gets the projection that draws a region that crosses the 180th meridian in one piece, and the longitudes of the region
    /// as an interval that goes on past 180 or before -180. The center of the map is the one of the projection when the
    /// region is not on its edge, else the center of the region.
    /// </summary>
    public static (RecenteredProjection Projection, double West, double East) Create(GeoProjection projection, GeoBounds region)
    {
        var width = region.East - region.West + 360;
        var first = projection.CenterLongitude - 180;
        var west = region.West - (360 * Math.Floor((region.West - first) / 360));
        return west + width <= first + 360
            ? (new RecenteredProjection(projection, projection.CenterLongitude), west, west + width)
            : (new RecenteredProjection(projection, region.West + (width / 2)), region.West, region.West + width);
    }

    protected override (double X, double Y) ProjectRadians(double lambda, double phi)
    {
        var longitude = lambda * 180 / Math.PI;
        if (longitude < _first - EdgeMargin)
        {
            longitude += 360;
        }
        else if (longitude > _last + EdgeMargin)
        {
            longitude -= 360;
        }

        if (IsCut)
        {
            // A longitude far out of range is still there: it stays out of the map
            if (longitude >= _first - EdgeMargin && longitude <= _last + EdgeMargin)
            {
                longitude = Math.Clamp(longitude, _first + EdgeMargin, _last - EdgeMargin);
            }

            longitude += _projection.CenterLongitude - CenterLongitude;
        }

        return _projection.Project(longitude, phi * 180 / Math.PI);
    }

    /// <summary>Cuts a ring along the edges of the map: its parts, each with its longitudes on the map. The parts of a ring that is cut are not closed.</summary>
    public IEnumerable<IReadOnlyList<GeoPosition>> CutRing(IReadOnlyList<GeoPosition> ring) => Cut(ring, ring: true);

    /// <summary>Cuts a line along the edges of the map: its parts, each with its longitudes on the map.</summary>
    public IEnumerable<IReadOnlyList<GeoPosition>> CutLine(IReadOnlyList<GeoPosition> line) => Cut(line, ring: false);

    private IEnumerable<IReadOnlyList<GeoPosition>> Cut(IReadOnlyList<GeoPosition> positions, bool ring)
    {
        var (min, max) = (double.PositiveInfinity, double.NegativeInfinity);
        foreach (var position in positions)
        {
            min = Math.Min(min, position.Longitude);
            max = Math.Max(max, position.Longitude);
        }

        // The projection moves the longitudes one by one. This is what a shape that crosses the 180th meridian without being
        // cut along it needs: its longitudes jump from one side to the other
        if (!IsCut || positions.Count == 0 || (min >= _first && max <= _last) || JumpsOverAntimeridian(positions))
        {
            yield return positions;
            yield break;
        }

        // The shape, and its copies one turn away: the parts of each that are on the map
        for (var turn = -360; turn <= 360; turn += 360)
        {
            if (!(max + turn > _first && min + turn < _last))
                continue;

            var moved = new List<GeoPosition>(positions.Count);
            foreach (var position in positions)
            {
                moved.Add(position with { Longitude = position.Longitude + turn });
            }

            if (min + turn >= _first && max + turn <= _last)
            {
                yield return moved;
            }
            else if (ring)
            {
                yield return ClipRing(ClipRing(moved, _first, keepEast: true), _last, keepEast: false);
            }
            else
            {
                foreach (var part in ClipLine(moved))
                {
                    yield return part;
                }
            }
        }
    }

    // The Sutherland–Hodgman algorithm: the parts of the ring on the side to keep, joined by edges along the meridian
    private static List<GeoPosition> ClipRing(List<GeoPosition> ring, double longitude, bool keepEast)
    {
        var result = new List<GeoPosition>(ring.Count + 4);
        for (var i = 0; i < ring.Count; i++)
        {
            var from = ring[i];
            var to = ring[(i + 1) % ring.Count];
            if (IsKept(from))
            {
                result.Add(from);
            }

            if (IsKept(from) != IsKept(to))
            {
                result.Add(Interpolate(from, to, longitude));
            }
        }

        return result;

        bool IsKept(GeoPosition position) => keepEast ? position.Longitude >= longitude : position.Longitude <= longitude;
    }

    private List<List<GeoPosition>> ClipLine(List<GeoPosition> line)
    {
        var parts = new List<List<GeoPosition>>();
        var part = new List<GeoPosition>();
        for (var i = 0; i < line.Count; i++)
        {
            var position = line[i];
            if (i > 0)
            {
                // The segment can enter the map, leave it, or cross it from one edge to the other
                var previous = line[i - 1];
                if (GetEdge(previous) is { } entry && GetEdge(position) != entry)
                {
                    part.Add(Interpolate(previous, position, entry));
                }

                if (GetEdge(position) is { } exit && GetEdge(previous) != exit)
                {
                    part.Add(Interpolate(previous, position, exit));
                    AddPart();
                }
            }

            if (GetEdge(position) is null)
            {
                part.Add(position);
            }
        }

        AddPart();
        return parts;

        // The edge of the map that a position is past
        double? GetEdge(GeoPosition position) => position.Longitude < _first ? _first : position.Longitude > _last ? _last : null;

        void AddPart()
        {
            if (part.Count > 1)
            {
                parts.Add(part);
            }

            part = [];
        }
    }

    private static GeoPosition Interpolate(GeoPosition from, GeoPosition to, double longitude)
    {
        var t = (longitude - from.Longitude) / (to.Longitude - from.Longitude);
        return new GeoPosition(longitude, from.Latitude + ((to.Latitude - from.Latitude) * t));
    }

    // An edge of exactly one turn is a parallel of the whole world, such as the one that closes Antarctica at the pole
    private static bool JumpsOverAntimeridian(IReadOnlyList<GeoPosition> positions)
    {
        for (var i = 1; i < positions.Count; i++)
        {
            if (Math.Abs(positions[i].Longitude - positions[i - 1].Longitude) is > 180 and < 360)
                return true;
        }

        return false;
    }

    private static bool JoinsEdges(GeoProjection projection)
    {
        // Just inside the edges: a projection can draw the meridian of the edges on either side
        const double Margin = 1e-6;
        foreach (var latitude in (ReadOnlySpan<double>)[-45, 0, 45])
        {
            var (x1, y1) = projection.Project(projection.CenterLongitude - 180 + Margin, latitude);
            var (x2, y2) = projection.Project(projection.CenterLongitude + 180 - Margin, latitude);
            if (!(Math.Abs(x1 - x2) < 1e-6 && Math.Abs(y1 - y2) < 1e-6))
                return false;
        }

        return true;
    }
}
