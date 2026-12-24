using Meziantou.Framework.Geo.Internals;

namespace Meziantou.Framework.Geo.Maps.Tool;

internal static class GeoBoxes
{
    // The parts of a country further than this from each other, in degrees, are in different boxes
    private const double MaxGap = 5;

    /// <summary>
    /// Gets the boxes of the parts of a country. The first one is the box of its main part, the extent of a map of the
    /// country: its largest polygon, its capitals, and the polygons near them, so that a country is not drawn with its
    /// overseas territories (French Guiana, the Caribbean Netherlands). The others are the boxes of its remote parts, each
    /// with the polygons that are near each other. A box can cross the 180th meridian.
    /// </summary>
    /// <exception cref="InvalidOperationException">A capital is far from every part of the country.</exception>
    public static IReadOnlyList<GeoBounds> GetCountryBoxes(GeoGeometry country, IReadOnlyCollection<GeoPosition> capitals)
    {
        var parts = country.GetSimpleGeometries().OfType<GeoPolygon>()
            .Where(polygon => polygon.Rings.Count > 0 && polygon.Rings[0].Count > 0)
            .Select(polygon => (Bounds: polygon.GetBounds()!.Value, Area: Math.Abs(GetArea(polygon.Rings[0]))))
            .ToList();
        if (parts.Count == 0)
            return [];

        // The point of a capital can be just outside of the border, which is more detailed, such as the one of Monaco
        foreach (var capital in capitals)
        {
            if (!parts.Exists(part => Expand(part.Bounds, MaxGap).Contains(capital)))
                throw new InvalidOperationException($"The capital at {capital} is far from every part of its country.");
        }

        var largest = parts.MaxBy(part => part.Area);
        var remaining = parts.ConvertAll(part => part.Bounds);
        remaining.Remove(largest.Bounds);
        var boxes = new List<GeoBounds>
        {
            Grow(Union([largest.Bounds, .. capitals.Select(capital => new GeoBounds(capital.Longitude, capital.Latitude, capital.Longitude, capital.Latitude))]), remaining),
        };
        while (remaining.Count > 0)
        {
            var box = remaining[^1];
            remaining.RemoveAt(remaining.Count - 1);
            boxes.Add(Grow(box, remaining));
        }

        return boxes;
    }

    /// <summary>Gets the smallest box that contains boxes. It crosses the 180th meridian when it is shorter this way, such as the box of the countries of Oceania.</summary>
    public static GeoBounds Union(IReadOnlyCollection<GeoBounds> boxes)
    {
        var longitudes = new LongitudeRange();
        foreach (var box in boxes)
        {
            longitudes.AddSides(box.West, box.East);
        }

        var (west, east) = longitudes.GetRange();
        return new GeoBounds(west, boxes.Min(box => box.South), east, boxes.Max(box => box.North));
    }

    /// <summary>
    /// Gets the boxes to cut the layers to, from the boxes of the parts of a region: they do not overlap, so that nothing is
    /// in two of them, and they do not cross the 180th meridian, where the data is cut.
    /// </summary>
    public static IReadOnlyList<GeoBounds> GetClipBoxes(IEnumerable<GeoBounds> boxes)
    {
        var result = new List<GeoBounds>();
        foreach (var box in boxes)
        {
            // A box that grows can overlap the ones that are already there
            var merged = box;
            while (result.FindIndex(other => other.Intersects(merged)) is >= 0 and var index)
            {
                merged = Union([result[index], merged]);
                result.RemoveAt(index);
            }

            result.Add(merged);
        }

        return [.. result.SelectMany(box => box.CrossesAntimeridian() ? new[] { box with { East = 180 }, box with { West = -180 } } : [box])];
    }

    /// <summary>Cuts a geometry to boxes that do not overlap: its parts in the boxes are one geometry.</summary>
    /// <param name="geometry">The geometry.</param>
    /// <param name="bounds">The bounds of the geometry.</param>
    /// <param name="boxes">The boxes, from <see cref="GetClipBoxes"/>.</param>
    /// <param name="clip">Cuts the geometry to a box it intersects.</param>
    public static GeoGeometry? Clip<T>(T geometry, GeoBounds bounds, IReadOnlyList<GeoBounds> boxes, Func<T, GeoBounds, GeoGeometry?> clip)
    {
        var parts = boxes.Where(box => box.Intersects(bounds)).Select(box => clip(geometry, box)).OfType<GeoGeometry>().ToList();
        if (parts.Count <= 1)
            return parts.FirstOrDefault();

        var simples = parts.SelectMany(part => part.GetSimpleGeometries()).ToList();
        if (simples.TrueForAll(simple => simple is GeoPolygon))
            return new GeoMultiPolygon(simples.Cast<GeoPolygon>());

        if (simples.TrueForAll(simple => simple is GeoLineString))
            return new GeoMultiLineString(simples.Cast<GeoLineString>());

        if (simples.TrueForAll(simple => simple is GeoPoint))
            return new GeoMultiPoint(simples.Select(simple => ((GeoPoint)simple).Position));

        return new GeoGeometryCollection(simples);
    }

    /// <summary>Extends a box to the boxes near it, step by step, and removes them from the list.</summary>
    private static GeoBounds Grow(GeoBounds box, List<GeoBounds> remaining)
    {
        bool added;
        do
        {
            added = false;
            for (var i = remaining.Count - 1; i >= 0; i--)
            {
                if (Expand(box, MaxGap).Intersects(remaining[i]))
                {
                    box = Union([box, remaining[i]]);
                    remaining.RemoveAt(i);
                    added = true;
                }
            }
        }
        while (added);

        return box;
    }

    private static GeoBounds Expand(GeoBounds bounds, double margin)
    {
        var (west, east) = (bounds.West - margin, bounds.East + margin);
        if ((bounds.CrossesAntimeridian() ? east - west + 360 : east - west) >= 360)
            return new GeoBounds(-180, bounds.South - margin, 180, bounds.North + margin);

        return new GeoBounds(west < -180 ? west + 360 : west, bounds.South - margin, east > 180 ? east - 360 : east, bounds.North + margin);
    }

    private static double GetArea(IReadOnlyList<GeoPosition> ring)
    {
        var area = 0.0;
        for (var i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            area += (a.Longitude * b.Latitude) - (b.Longitude * a.Latitude);
        }

        return area / 2;
    }
}
