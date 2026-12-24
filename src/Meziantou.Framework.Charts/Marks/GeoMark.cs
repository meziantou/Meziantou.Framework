namespace Meziantou.Framework.Charts;

/// <summary>
/// Draws a geometry per row on a map: its polygons are filled (a choropleth when the <see cref="Mark{T}.Fill"/> channel
/// is mapped by the color scale), its lines are stroked and its points are dots. The plot uses
/// <see cref="GeoCoordinates"/> by default when it has a geo mark.
/// </summary>
/// <typeparam name="T">The type of the rows, such as <see cref="GeoFeature"/>.</typeparam>
/// <remarks>
/// Without a fill, the polygons are light gray, a base map; a row whose fill value is missing is light gray too. The
/// polygons are filled with the even-odd rule, so their holes stay empty whatever the order of their rings. The mark
/// draws only in geographic coordinates. A <see cref="GeoGeometryCollection"/> draws each of its geometries.
/// </remarks>
public sealed class GeoMark<T> : Mark<T>
{
    // The geometry of a row is stored as a list of numbers: a code, then the positions
    private const double RingCode = 1;
    private const double LineCode = 2;
    private const double PointCode = 3;

    /// <summary>Initializes a new instance of the <see cref="GeoMark{T}"/> class.</summary>
    /// <param name="data">The rows.</param>
    /// <param name="geometry">The channel of the geometry of a row, such as <see cref="GeoFeature.Geometry"/>.</param>
    public GeoMark(IEnumerable<T> data, Func<T, GeoGeometry?> geometry)
        : base(data)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        Geometry = geometry;
    }

    /// <summary>Gets the channel of the geometry of a row.</summary>
    public Func<T, GeoGeometry?> Geometry { get; }

    /// <summary>Gets or sets the radius of the dots of the points of the geometries, in pixels. The default is 3.</summary>
    public double PointRadius { get; set; } = 3;

    internal override MarkTraits GetTraits(MarkData data) => MarkTraits.PreferGeo;

    private protected override void PrepareChannels(IReadOnlyList<T> rows, MarkData data)
    {
        var sets = new IReadOnlyList<double>[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            sets[i] = Encode(Geometry(rows[i]));
        }

        data.Sets = sets;
    }

    internal override IEnumerable<GeoPosition> GetGeoPositions(MarkData data)
    {
        if (data.Sets is null)
            yield break;

        foreach (var set in data.Sets)
        {
            foreach (var (_, positions) in Decode(set))
            {
                foreach (var position in positions)
                {
                    yield return position;
                }
            }
        }
    }

    internal override void Render(RenderContext context, MarkData data, SceneGroup group)
    {
        if (data.Sets is null || context.Coordinates is not GeoSystem system)
            return;

        // On the map of a pole, or of a region that crosses the antimeridian, the meridians 180°W and 180°E are the same line:
        // the edges of the shapes the data cuts along the antimeridian are filled but not outlined
        var joinsAntimeridian = system.JoinsMeridians(-180, 180);

        // The shapes that cross the edge of a map that is not the one of the projection are cut along it: their edges would go
        // through the whole map
        var recentered = system.Projection as RecenteredProjection;
        for (var i = 0; i < data.Count; i++)
        {
            // Sized for a command per position and a close command per ring, the commands of the paths when every position
            // projects and no segment gets intermediate points: the builders then neither grow nor copy their commands
            var (areaCapacity, lineCapacity) = GetCapacities(data.Sets[i]);
            var areas = new PathBuilder(areaCapacity);
            var lines = new PathBuilder(lineCapacity);
            var points = new List<GeoPosition>();
            List<IReadOnlyList<GeoPosition>>? rings = joinsAntimeridian ? [] : null;
            foreach (var (code, positions) in Decode(data.Sets[i]))
            {
                switch (code)
                {
                    case RingCode when recentered is not null:
                        foreach (var part in recentered.CutRing(positions))
                        {
                            AddRing(part);
                        }

                        break;
                    case RingCode:
                        AddRing(positions);
                        break;
                    case LineCode when recentered is not null:
                        foreach (var part in recentered.CutLine(positions))
                        {
                            system.AddPolyline(lines, part, close: false);
                        }

                        break;
                    case LineCode:
                        system.AddPolyline(lines, positions, close: false);
                        break;
                    default:
                        points.AddRange(positions);
                        break;
                }
            }

            void AddRing(IReadOnlyList<GeoPosition> ring)
            {
                system.AddPolyline(areas, ring, close: true);
                rings?.Add(ring);
            }

            if (!areas.IsEmpty)
            {
                var fill = data.Fill is null ? FillColor ?? context.Theme.GridColor : data.Fill.IsMissing(i) ? context.Theme.GridColor : GetFill(context, data, i);
                var stroke = data.Stroke is null && StrokeColor is null ? context.Theme.MarkStrokeColor : GetStroke(context, data, i);
                var cut = rings is not null && rings.Exists(ring => GeoSystem.HasEdgeAlong(ring, -180, 180));
                var area = new ScenePath(areas.Build())
                {
                    Fill = fill,
                    FillRule = SceneFillRule.EvenOdd,
                    StrokeWidth = StrokeWidth ?? 0.5,
                    LineJoin = SceneLineJoin.Round,
                };
                if (!cut)
                {
                    area.Stroke = stroke;
                }

                group.Add(Decorate(area, data, i));
                if (cut)
                {
                    var outline = new PathBuilder();
                    foreach (var ring in rings!)
                    {
                        system.AddRingOutline(outline, ring, -180, 180);
                    }

                    if (!outline.IsEmpty)
                    {
                        group.Add(new ScenePath(outline.Build()) { Stroke = stroke, StrokeWidth = StrokeWidth ?? 0.5, LineJoin = SceneLineJoin.Round });
                    }
                }
            }

            if (!lines.IsEmpty)
            {
                group.Add(Decorate(new ScenePath(lines.Build())
                {
                    Stroke = GetStroke(context, data, i),
                    StrokeWidth = StrokeWidth ?? context.Theme.LineWidth,
                    LineJoin = SceneLineJoin.Round,
                    LineCap = SceneLineCap.Round,
                }, data, i));
            }

            foreach (var point in points)
            {
                var (x, y) = system.Project(point.Longitude, point.Latitude);
                if (!double.IsFinite(x) || !double.IsFinite(y))
                    continue;

                var circle = new SceneCircle(x, y, PointRadius) { Fill = GetFill(context, data, i) };
                if (data.Stroke is not null || StrokeColor is not null)
                {
                    circle.Stroke = GetStroke(context, data, i);
                    circle.StrokeWidth = StrokeWidth ?? 1;
                }

                group.Add(Decorate(circle, data, i));
            }
        }
    }

    private static (int Areas, int Lines) GetCapacities(IReadOnlyList<double>? values)
    {
        if (values is null)
            return (0, 0);

        var areas = 0;
        var lines = 0;
        var index = 0;
        while (index + 1 < values.Count)
        {
            var count = (int)values[index + 1];
            switch (values[index])
            {
                case RingCode:
                    areas += count + 1;
                    break;

                case LineCode:
                    lines += count;
                    break;
            }

            index += 2 + (2 * count);
        }

        return (areas, lines);
    }

    private static double[] Encode(GeoGeometry? geometry)
    {
        if (geometry is null)
            return [];

        // The length is computed first so the numbers are written to their final array, without growing a list and
        // copying it: a code and a count per ring or line string, then the points, after them, as one more part
        var length = 0;
        var pointCount = 0;
        foreach (var simple in geometry.GetSimpleGeometries())
        {
            switch (simple)
            {
                case GeoPolygon polygon:
                    var rings = polygon.Rings;
                    for (var i = 0; i < rings.Count; i++)
                    {
                        length += 2 + (2 * rings[i].Count);
                    }

                    break;

                case GeoLineString lineString:
                    length += 2 + (2 * lineString.Positions.Count);
                    break;

                case GeoPoint:
                    pointCount++;
                    break;
            }
        }

        if (pointCount > 0)
        {
            length += 2 + (2 * pointCount);
        }

        if (length is 0)
            return [];

        var values = new double[length];
        var index = 0;
        void Add(double code, IReadOnlyList<GeoPosition> positions)
        {
            values[index++] = code;
            values[index++] = positions.Count;
            for (var i = 0; i < positions.Count; i++)
            {
                var position = positions[i];
                values[index++] = position.Longitude;
                values[index++] = position.Latitude;
            }
        }

        var pointIndex = length - (2 * pointCount);
        if (pointCount > 0)
        {
            values[pointIndex - 2] = PointCode;
            values[pointIndex - 1] = pointCount;
        }

        foreach (var simple in geometry.GetSimpleGeometries())
        {
            switch (simple)
            {
                case GeoPolygon polygon:
                    var rings = polygon.Rings;
                    for (var i = 0; i < rings.Count; i++)
                    {
                        Add(RingCode, rings[i]);
                    }

                    break;

                case GeoLineString lineString:
                    Add(LineCode, lineString.Positions);
                    break;

                case GeoPoint point:
                    values[pointIndex++] = point.Position.Longitude;
                    values[pointIndex++] = point.Position.Latitude;
                    break;
            }
        }

        return values;
    }

    private static IEnumerable<(double Code, GeoPosition[] Positions)> Decode(IReadOnlyList<double>? values)
    {
        if (values is null)
            yield break;

        var index = 0;
        while (index + 1 < values.Count)
        {
            var code = values[index];
            var count = (int)values[index + 1];
            index += 2;
            var positions = new GeoPosition[count];
            for (var j = 0; j < count; j++)
            {
                positions[j] = new GeoPosition(values[index], values[index + 1]);
                index += 2;
            }

            yield return (code, positions);
        }
    }
}
