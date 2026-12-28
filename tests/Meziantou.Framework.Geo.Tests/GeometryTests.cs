using Meziantou.Framework.Geo.Internals;

namespace Meziantou.Framework.Geo.Tests;

public sealed class GeometryTests
{
    [Fact]
    public void LabelPosition()
    {
        // The centroid of the largest polygon; a hole does not move it
        var square = new GeoPolygon([[new(0, 0), new(2, 0), new(2, 2), new(0, 2), new(0, 0)], [new(0.1, 0.1), new(0.2, 0.1), new(0.2, 0.2)]]);
        var island = new GeoPolygon([[new(10, 10), new(10.5, 10), new(10.5, 10.5)]]);
        Assert.Equal(new GeoPosition(1, 1), new GeoMultiPolygon([island, square]).LabelPosition);

        // A triangle: the mean of its corners
        var (longitude, latitude, _) = new GeoPolygon([[new(0, 0), new(3, 0), new(0, 3)]]).LabelPosition!.Value;
        Assert.Equal(1, longitude, 1e-12);
        Assert.Equal(1, latitude, 1e-12);

        // A flat ring, lines, points, collections, and nothing
        Assert.Equal(new GeoPosition(1, 0), new GeoPolygon([[new(0, 0), new(2, 0)]]).LabelPosition);
        Assert.Equal(new GeoPosition(1, 2), new GeoGeometryCollection([new GeoPolygon([]), new GeoLineString([new(0, 0), new(2, 4)]), new GeoPoint(new(50, 50))]).LabelPosition);
        Assert.Equal(new GeoPosition(2, 3), new GeoMultiPoint([new(1, 2), new(3, 4)]).LabelPosition);
        Assert.Equal(new GeoPosition(1, 1), new GeoGeometryCollection([new GeoPoint(new(9, 9)), square]).LabelPosition);
        Assert.Null(new GeoMultiPoint([]).LabelPosition);
        Assert.Null(new GeoGeometryCollection([]).LabelPosition);
    }

    [Fact]
    public void BoundsAndPositions()
    {
        var geometry = new GeoGeometryCollection([new GeoPoint(new(5, -2)), new GeoMultiLineString([new GeoLineString([new(-1, 3), new(2, 8)])])]);
        Assert.Equal(new GeoBounds(-1, -2, 5, 8), geometry.GetBounds());
        Assert.Equal([new GeoPosition(5, -2), new(-1, 3), new(2, 8)], geometry.GetPositions());
        Assert.False(geometry.IsEmpty);
        Assert.True(new GeoMultiPolygon([]).IsEmpty);
        Assert.Null(new GeoMultiPolygon([]).GetBounds());
        Assert.Equal([GeoGeometryType.Point, GeoGeometryType.LineString], geometry.GetSimpleGeometries().Select(simple => simple.Type));
        Assert.HasCount(2, new GeoMultiPoint([new(0, 0), new(1, 1)]).GetSimpleGeometries());

        var bounds = new GeoBounds(0, 0, 10, 10);
        Assert.True(bounds.Contains(new GeoPosition(10, 0)));
        Assert.False(bounds.Contains(new GeoPosition(10.1, 0)));
        Assert.Equal(new GeoBounds(-5, 0, 10, 20), bounds.Union(new GeoBounds(-5, 5, 0, 20)));

        GeoFeatureCollection features = [new GeoFeature(new GeoPoint(new(1, 2))), new GeoFeature(geometry: null), new GeoFeature(new GeoPoint(new(-3, 4)))];
        Assert.Equal(new GeoBounds(-3, 2, 1, 4), features.GetBounds());
        Assert.Null(new GeoFeatureCollection().GetBounds());
    }

    [Fact]
    public void Contains()
    {
        #region Geo_Contains
        // A square with a square hole
        var polygon = new GeoPolygon(
        [
            [new(0, 0), new(10, 0), new(10, 10), new(0, 10), new(0, 0)],
            [new(4, 4), new(6, 4), new(6, 6), new(4, 6), new(4, 4)],
        ]);

        Assert.True(polygon.Contains(new GeoPosition(Longitude: 2, Latitude: 2)));
        Assert.False(polygon.Contains(new GeoPosition(Longitude: 5, Latitude: 5))); // in the hole
        Assert.False(polygon.Contains(new GeoPosition(Longitude: 12, Latitude: 5)));
        #endregion

        var multiPolygon = new GeoMultiPolygon([polygon, new GeoPolygon([[new(20, 20), new(30, 20), new(30, 30)]])]);
        Assert.True(multiPolygon.Contains(new GeoPosition(29, 21)));
        Assert.False(multiPolygon.Contains(new GeoPosition(5, 5)));
    }

    [Fact]
    public void Contains_LatitudesOfTheRings()
    {
        // The positions at the lowest and the highest latitudes of the rings, and just inside them: a ring is skipped
        // when the position is not between its lowest and highest latitudes
        var polygon = new GeoPolygon(
        [
            [new(0, 0), new(10, 0), new(10, 10), new(0, 10), new(0, 0)],
            [new(4, 4), new(6, 4), new(6, 6), new(4, 6), new(4, 4)],
        ]);

        foreach (var latitude in (double[])[-1, 0, 1e-12, 4, 5, 6, 10 - 1e-12, 10, 11])
        {
            foreach (var longitude in (double[])[-1, 0, 2, 4, 5, 6, 8, 10, 11])
            {
                var position = new GeoPosition(longitude, latitude);
                Assert.Equal(ContainsReference(polygon, position), polygon.Contains(position));
            }
        }

        // A NaN never skips a ring
        Assert.False(polygon.Contains(new GeoPosition(5, double.NaN)));
        var withNaN = new GeoPolygon([[new(0, double.NaN), new(10, 0), new(10, 10), new(0, 10)]]);
        foreach (var position in (GeoPosition[])[new(5, 5), new(9, 1), new(1, 9), new(5, -1), new(5, 11)])
        {
            Assert.Equal(ContainsReference(withNaN, position), withNaN.Contains(position));
        }

        Assert.True(withNaN.Contains(new GeoPosition(9, 5)));
        Assert.False(new GeoPolygon([]).Contains(new GeoPosition(0, 0)));
        Assert.False(new GeoPolygon([[]]).Contains(new GeoPosition(0, 0)));
    }

    [Fact]
    public void Contains_Countries()
    {
        // Every vertex of the countries is tested, with positions around it, against the test without the shortcuts
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "countries-110m.geojson");
        var polygons = GeoJson.Parse(File.ReadAllText(path)).Select(country => country.Geometry!).SelectMany(geometry => geometry.GetSimpleGeometries()).OfType<GeoPolygon>().ToArray();
        var positions = polygons.SelectMany(polygon => polygon.GetPositions()).Where((_, index) => index % 7 == 0).SelectMany(position => (GeoPosition[])[position, position with { Longitude = position.Longitude + 0.01 }, position with { Latitude = position.Latitude - 0.01 }]).ToArray();
        foreach (var polygon in polygons)
        {
            var multiPolygon = new GeoMultiPolygon([polygon]);
            foreach (var position in positions)
            {
                var expected = ContainsReference(polygon, position);
                Assert.Equal(expected, polygon.Contains(position));
                Assert.Equal(expected, multiPolygon.Contains(position));
            }
        }
    }

    // The even-odd rule over every edge of every ring, as GeoPolygon.Contains computes it, without skipping a ring
    private static bool ContainsReference(GeoPolygon polygon, GeoPosition position)
    {
        var inside = false;
        foreach (var ring in polygon.Rings)
        {
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                var (a, b) = ring[i].Latitude <= ring[j].Latitude ? (ring[i], ring[j]) : (ring[j], ring[i]);
                if ((a.Latitude > position.Latitude) != (b.Latitude > position.Latitude) &&
                    position.Longitude < ((b.Longitude - a.Longitude) * (position.Latitude - a.Latitude) / (b.Latitude - a.Latitude)) + a.Longitude)
                {
                    inside = !inside;
                }
            }
        }

        return inside;
    }

    [Fact]
    public void Distance()
    {
        #region Geo_Distance
        var paris = new GeoPosition(Longitude: 2.35, Latitude: 48.86);
        var london = new GeoPosition(Longitude: -0.13, Latitude: 51.51);

        // The great-circle distance, in meters
        Assert.Equal(343.5, paris.GetDistance(london) / 1000, 1);
        Assert.Equal(343.5, new GeoLineString([paris, london]).GetLength() / 1000, 1);
        #endregion

        Assert.Equal(0, paris.GetDistance(paris));
        Assert.Equal(Math.PI * GeoPosition.EarthRadius, new GeoPosition(0, 90).GetDistance(new GeoPosition(0, -90)), 1e-6);
        Assert.Equal(Math.PI * GeoPosition.EarthRadius, new GeoPosition(0, 0).GetDistance(new GeoPosition(180, 0)), 1e-6);
    }

    [Fact]
    public void Position_MeasureAndTime()
    {
        #region Geo_PositionMeasureAndTime
        // The measure and the time are optional, set with an object initializer
        var position = new GeoPosition(Longitude: 2.35, Latitude: 48.86, Altitude: 35)
        {
            Measure = 1250,
            Time = new DateTimeOffset(2024, 9, 1, 7, 0, 0, TimeSpan.Zero),
        };

        // A with expression keeps the values it does not set
        var moved = position with { Longitude = 2.36 };
        Assert.Equal(1250, moved.Measure);
        Assert.Equal(position.Time, moved.Time);
        Assert.Null(new GeoPosition(2.35, 48.86).Time);
        #endregion

        Assert.Equal(35, position.Altitude);
        Assert.Equal(new GeoPosition(2.35, 48.86, 35), position with { Measure = null, Time = null });
        Assert.Null((position with { Altitude = null }).Altitude);
        Assert.Equal(1250, (position with { Altitude = null }).Measure);
        Assert.NotEqual(position, position with { Measure = 0 });
        Assert.NotEqual(new GeoPosition(1, 2), new GeoPosition(1, 2) { Measure = 0 });
        Assert.NotEqual(new GeoPosition(1, 2), new GeoPosition(1, 2) { Time = DateTimeOffset.MinValue });
        Assert.NotEqual(new GeoPosition(1, 2), new GeoPosition(1, 2, 0));

        // The times are compared as instants, as DateTimeOffset does, and keep their offset
        var local = position with { Time = new DateTimeOffset(2024, 9, 1, 9, 0, 0, TimeSpan.FromHours(2)) };
        Assert.Equal(position, local);
        Assert.Equal(position.GetHashCode(), local.GetHashCode());
        Assert.Equal(TimeSpan.FromHours(2), local.Time!.Value.Offset);
        Assert.Equal(new DateTimeOffset(2024, 9, 1, 9, 0, 0, TimeSpan.FromHours(2)).Ticks, local.Time.Value.Ticks);

        var (longitude, latitude, altitude) = position;
        Assert.Equal((2.35, 48.86, 35.0), (longitude, latitude, altitude!.Value));
        Assert.Equal("GeoPosition { Longitude = 1, Latitude = 2, Altitude = , Measure = 3, Time =  }", (new GeoPosition(1, 2) { Measure = 3 }).ToString());

        // The optional values do not use Nullable<T> fields, so a position stays small
        Assert.True(System.Runtime.CompilerServices.Unsafe.SizeOf<GeoPosition>() <= 48);
    }

    [Fact]
    public void Operations_KeepMeasuresAndTimes()
    {
        var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var line = new GeoLineString(
        [
            new GeoPosition(0, 0, 0) { Measure = 0, Time = start },
            new GeoPosition(10, 0, 100) { Measure = 10, Time = start.AddMinutes(10) },
            new GeoPosition(10, 0.0001, 100) { Measure = 11, Time = start.AddMinutes(11) },
            new GeoPosition(20, 0) { Measure = 20, Time = start.AddMinutes(20) },
        ]);

        // The position where the line leaves the box gets interpolated values; the altitude needs both ends to have one
        var clipped = Assert.IsType<GeoLineString>(line.Clip(new GeoBounds(-1, -1, 5, 1)));
        Assert.Equal([line.Positions[0], new GeoPosition(5, 0, 50) { Measure = 5, Time = start.AddMinutes(5) }], clipped.Positions);
        var end = Assert.IsType<GeoLineString>(line.Clip(new GeoBounds(15, -1, 25, 1))).Positions[0];
        Assert.Equal(new GeoPosition(15, 0.00005) { Measure = 15.5, Time = start.AddMinutes(15.5) }, end);

        // The positions that are kept keep their values
        Assert.Equal([line.Positions[0], line.Positions[3]], Assert.IsType<GeoLineString>(line.Simplify(0.01)).Positions);
        Assert.Equal(line.Positions, line.Transform(position => position with { Longitude = position.Longitude }).GetPositions());

        // A GPS that does not move records the same location at different times: the first one is kept
        var stop = new GeoLineString([new GeoPosition(0, 0) { Time = start }, new GeoPosition(0, 0) { Time = start.AddMinutes(1) }, new GeoPosition(1, 1) { Time = start.AddMinutes(2) }]);
        Assert.Equal([stop.Positions[0], stop.Positions[2]], Assert.IsType<GeoLineString>(stop.MakeValid()).Positions);
    }

    [Fact]
    public void Constructors_RejectNull()
    {
        Assert.Throws<ArgumentNullException>(() => new GeoLineString(null!));
        Assert.Throws<ArgumentNullException>(() => new GeoPolygon(null!));
        Assert.Throws<ArgumentNullException>(() => new GeoPolygon([null!]));
        Assert.Throws<ArgumentException>(() => new GeoMultiPolygon([null!]));
        Assert.Throws<ArgumentException>(() => new GeoGeometryCollection([null!]));
        Assert.Throws<ArgumentNullException>(() => new GeoFeatureCollection().Add(null!));
        Assert.Throws<ArgumentNullException>(() => new GeoFeatureCollection(null!));
    }

    [Fact]
    public void BuildFeatures()
    {
        #region Geo_BuildFeatures
        var cities = new GeoFeatureCollection
        {
            new GeoFeature(
                new GeoPoint(new GeoPosition(Longitude: 2.35, Latitude: 48.86)),
                new Dictionary<string, object?> { ["name"] = "Paris", ["population"] = 2_100_000 },
                id: "paris"),
            new GeoFeature(
                new GeoPoint(new GeoPosition(Longitude: -0.13, Latitude: 51.51)),
                new Dictionary<string, object?> { ["name"] = "London", ["population"] = 8_900_000 },
                id: "london"),
        };

        var json = GeoJson.Format(cities);
        Assert.StartsWith("""{"type":"FeatureCollection","features":[{"type":"Feature","id":"paris",""", json);
        #endregion
    }

    [Fact]
    public void MakeValid_BowTie()
    {
        #region GeoGeometry_MakeValid
        // A ring that crosses itself: a bow-tie
        var bowTie = new GeoPolygon([[new(0, 0), new(2, 2), new(2, 0), new(0, 2), new(0, 0)]]);

        // It becomes its two triangles, whose exterior rings turn counter-clockwise
        var repaired = Assert.IsType<GeoMultiPolygon>(bowTie.MakeValid());
        Assert.HasCount(2, repaired.Polygons);
        #endregion

        foreach (var polygon in repaired.Polygons)
        {
            Assert.Equal(1, GetSignedArea(polygon.Rings[0]), 1e-9);
        }
    }

    [Fact]
    public void MakeValid_OrientsRings()
    {
        // A clockwise exterior ring and a counter-clockwise hole: the same area, reoriented
        var polygon = new GeoPolygon(
        [
            [new(0, 0), new(0, 10), new(10, 10), new(10, 0), new(0, 0)],
            [new(4, 4), new(6, 4), new(6, 6), new(4, 6), new(4, 4)],
        ]);
        var repaired = Assert.IsType<GeoPolygon>(polygon.MakeValid());
        Assert.HasCount(2, repaired.Rings);
        Assert.Equal(100, GetSignedArea(repaired.Rings[0]), 1e-9);
        Assert.Equal(-4, GetSignedArea(repaired.Rings[1]), 1e-9);
        Assert.Equal(repaired.Rings[0][0], repaired.Rings[0][^1]);
        Assert.Equal(96, GetArea(repaired), 1e-9);
    }

    [Fact]
    public void MakeValid_HoleCrossingTheExteriorRing()
    {
        // The hole sticks out of the square: the even-odd rule keeps the part of the hole that is outside
        var polygon = new GeoPolygon(
        [
            [new(0, 0), new(10, 0), new(10, 10), new(0, 10), new(0, 0)],
            [new(8, 4), new(12, 4), new(12, 6), new(8, 6), new(8, 4)],
        ]);
        var repaired = polygon.MakeValid();
        Assert.Equal(100, GetArea(repaired), 1e-9);
        Assert.DoesNotContain(((GeoMultiPolygon)repaired).Polygons, part => part.Contains(new GeoPosition(9, 5)));
        Assert.Contains(((GeoMultiPolygon)repaired).Polygons, part => part.Contains(new GeoPosition(11, 5)));
    }

    [Fact]
    public void MakeValid_MultiPolygonUnion()
    {
        // Two overlapping squares become one polygon; a figure-eight touches itself at a vertex and stays one area
        var multiPolygon = new GeoMultiPolygon(
        [
            new GeoPolygon([[new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 0)]]),
            new GeoPolygon([[new(2, 2), new(6, 2), new(6, 6), new(2, 6), new(2, 2)]]),
        ]);
        var repaired = Assert.IsType<GeoMultiPolygon>(multiPolygon.MakeValid());
        Assert.HasCount(1, repaired.Polygons);
        Assert.Equal(28, GetArea(repaired), 1e-9);

        var figureEight = new GeoPolygon([[new(0, 0), new(1, 1), new(2, 0), new(2, 2), new(1, 1), new(0, 2), new(0, 0)]]);
        Assert.Equal(2, GetArea(figureEight.MakeValid()), 1e-9);

        // Repeated positions are removed from lines; points are unchanged
        Assert.HasCount(2, Assert.IsType<GeoLineString>(new GeoLineString([new(0, 0), new(0, 0), new(1, 1)]).MakeValid()).Positions);
        var point = new GeoPoint(new(1, 2));
        Assert.Same(point, point.MakeValid());
        Assert.True(new GeoPolygon([[new(0, 0), new(1, 1), new(2, 2), new(0, 0)]]).MakeValid().IsEmpty);
        Assert.Throws<InvalidOperationException>(() => new GeoPolygon([[new(0, 0), new(1e6, 0), new(0, 1)]]).MakeValid());
    }

    [Fact]
    public void PolygonOperations_LineGoneOverManyTimes()
    {
        // The passes over the line cancel each other two by two: an odd number of them gives the same area as one
        var once = CreatePolygon(passes: 1);
        var manyTimes = CreatePolygon(passes: 1201);
        var bounds = new GeoBounds(1, 1, 8, 20);
        var square = new GeoPolygon([[new(1, 1), new(8, 1), new(8, 20), new(1, 20), new(1, 1)]]);

        var repaired = once.MakeValid();
        Assert.False(repaired.IsEmpty);
        AssertSamePositions(repaired, manyTimes.MakeValid());
        AssertSamePositions(once.Clip(bounds), manyTimes.Clip(bounds));
        AssertSamePositions(once.Union(square), manyTimes.Union(square));
        AssertSamePositions(once.Intersection(square), manyTimes.Intersection(square));
        AssertSamePositions(once.Difference(square), manyTimes.Difference(square));
        AssertSamePositions(once.Simplify(0.01), manyTimes.Simplify(0.01));

        // A line that goes over the polygon an even number of times, half of them each way, separates nothing
        AssertSamePositions(CreatePolygon(passes: 2).MakeValid(), CreatePolygon(passes: 1200).MakeValid());

        // A ring that zigzags 600 times, then goes over a line that crosses the zigzags
        static GeoPolygon CreatePolygon(int passes)
        {
            var ring = new List<GeoPosition>();
            for (var i = 0; i < 300; i++)
            {
                ring.Add(new(0, i * 0.1));
                ring.Add(new(10, (i * 0.1) + 0.03));
            }

            for (var i = 0; i <= passes; i++)
            {
                ring.Add(new(5, i % 2 is 0 ? -1 : 40));
            }

            ring.Add(ring[0]);
            return new GeoPolygon([ring]);
        }

        static void AssertSamePositions(GeoGeometry? expected, GeoGeometry? actual)
        {
            Assert.NotNull(expected);
            Assert.NotNull(actual);
            Assert.Equal(WellKnownText.Format(expected), WellKnownText.Format(actual));
        }
    }

    [Fact]
    public void Clip()
    {
        #region GeoGeometry_Clip
        var square = new GeoPolygon([[new(0, 0), new(10, 0), new(10, 10), new(0, 10), new(0, 0)]]);
        var bounds = new GeoBounds(West: 5, South: -5, East: 15, North: 5);

        // The quarter of the square that is inside the box
        var clipped = Assert.IsType<GeoPolygon>(square.Clip(bounds));
        Assert.Equal(new GeoBounds(5, 0, 10, 5), clipped.GetBounds());

        // A line that leaves the box and comes back is cut in two
        var line = new GeoLineString([new(6, 1), new(20, 1), new(20, 2), new(6, 2)]);
        var pieces = Assert.IsType<GeoMultiLineString>(line.Clip(bounds));
        Assert.HasCount(2, pieces.LineStrings);
        #endregion

        Assert.Equal([new GeoPosition(6, 1), new(15, 1)], pieces.LineStrings[0].Positions);
        Assert.Equal([new GeoPosition(15, 2), new(6, 2)], pieces.LineStrings[1].Positions);
        Assert.Same(square, square.Clip(new GeoBounds(-1, -1, 11, 11)));
        Assert.Null(square.Clip(new GeoBounds(20, 20, 30, 30)));
        Assert.Null(new GeoPoint(new(0, 0)).Clip(new GeoBounds(1, 1, 2, 2)));
        Assert.HasCount(1, Assert.IsType<GeoMultiPoint>(new GeoMultiPoint([new(0, 0), new(6, 0)]).Clip(bounds)).Positions);
        Assert.Equal(25, GetArea(new GeoMultiPolygon([square]).Clip(bounds)!), 1e-9);
        Assert.IsType<GeoGeometryCollection>(new GeoGeometryCollection([square, new GeoPoint(new(50, 50))]).Clip(bounds));
        Assert.Throws<ArgumentException>("bounds", () => square.Clip(new GeoBounds(0, 10, 10, 0)));
        Assert.Throws<ArgumentException>("bounds", () => square.Clip(new GeoBounds(double.NaN, 0, 10, 10)));

        // A line that only touches the box at a corner, and one that goes along an edge
        Assert.Equal(new GeoPosition(5, 5), Assert.IsType<GeoPoint>(new GeoLineString([new(0, 10), new(5, 5), new(0, 0)]).Clip(bounds)).Position);
        Assert.Equal([new GeoPosition(5, -5), new(5, 5)], Assert.IsType<GeoLineString>(new GeoLineString([new(5, -10), new(5, 10)]).Clip(bounds)).Positions);
    }

    [Fact]
    public void Simplify()
    {
        #region GeoGeometry_Simplify
        // A line with a small zigzag, about 100 meters wide
        var line = new GeoLineString([new(0, 0), new(1, 0.0005), new(2, -0.0005), new(3, 0)]);

        // The positions closer than 0.001° to the simplified line are removed
        var simplified = Assert.IsType<GeoLineString>(line.Simplify(tolerance: 0.001));
        Assert.Equal([new GeoPosition(0, 0), new(3, 0)], simplified.Positions);
        #endregion

        Assert.Same(line, line.Simplify(0));
        Assert.HasCount(4, Assert.IsType<GeoLineString>(line.Simplify(0.0001)).Positions);
        Assert.Throws<ArgumentOutOfRangeException>("tolerance", () => line.Simplify(-1));
        Assert.Throws<ArgumentOutOfRangeException>("tolerance", () => line.Simplify(double.NaN));

        // A polygon smaller than the tolerance collapses; a larger one keeps its corners
        var small = new GeoPolygon([[new(0, 0), new(0.0001, 0), new(0.0001, 0.0001), new(0, 0.0001), new(0, 0)]]);
        Assert.Null(small.Simplify(0.001));
        var square = new GeoPolygon([[new(0, 0), new(5, 0.0001), new(10, 0), new(10, 10), new(0, 10), new(0, 0)]]);
        var simplifiedSquare = Assert.IsType<GeoPolygon>(square.Simplify(0.01));
        Assert.HasCount(5, simplifiedSquare.Rings[0]);
        Assert.Equal(100, GetArea(simplifiedSquare), 1e-9);
        Assert.Null(new GeoMultiPolygon([small]).Simplify(0.001));
        Assert.IsType<GeoMultiLineString>(new GeoMultiLineString([line]).Simplify(0.001));
        var point = new GeoPoint(new(1, 1));
        Assert.Same(point, point.Simplify(1));
    }

    [Fact]
    public void BooleanOperations()
    {
        #region GeoGeometry_BooleanOperations
        var a = new GeoPolygon([[new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 0)]]);
        var b = new GeoPolygon([[new(2, 2), new(6, 2), new(6, 6), new(2, 6), new(2, 2)]]);

        var union = a.Union(b);               // an area of 28 square degrees
        var intersection = a.Intersection(b); // the square from (2, 2) to (4, 4)
        var difference = a.Difference(b);     // a with a corner cut away
        #endregion

        Assert.Equal(28, GetArea(union!), 1e-9);
        Assert.Equal(new GeoBounds(2, 2, 4, 4), intersection!.GetBounds());
        Assert.Equal(12, GetArea(difference!), 1e-9);
        Assert.Null(a.Intersection(new GeoPolygon([[new(10, 10), new(11, 10), new(11, 11), new(10, 10)]])));
        Assert.Null(a.Difference(a));

        // A square with a hole minus a square that covers the hole and more: the hole grows
        var withHole = new GeoPolygon([[new(0, 0), new(10, 0), new(10, 10), new(0, 10), new(0, 0)], [new(4, 4), new(6, 4), new(6, 6), new(4, 6), new(4, 4)]]);
        Assert.Equal(91, GetArea(withHole.Difference(new GeoPolygon([[new(3, 3), new(6, 3), new(6, 6), new(3, 6), new(3, 3)]]))!), 1e-9);

        Assert.Throws<InvalidOperationException>(() => new GeoPoint(new(0, 0)).Union(a));
        Assert.Throws<ArgumentException>("other", () => a.Union(new GeoLineString([new(0, 0), new(1, 1)])));
        Assert.Throws<ArgumentNullException>("other", () => a.Union(null!));
    }

    [Fact]
    public void TransformAndBoundaryLines()
    {
        #region GeoGeometry_Transform
        // A point in Web Mercator (EPSG:3857), in meters, converted to a longitude and a latitude
        var mercator = new GeoPoint(new GeoPosition(261_600, 6_250_600));
        var projection = new MercatorProjection();
        var point = (GeoPoint)mercator.Transform(position => projection.Invert(position.Longitude / 6_378_137, position.Latitude / 6_378_137)!.Value);
        #endregion

        Assert.Equal(2.35, point.Position.Longitude, 0.01);
        Assert.Equal(48.86, point.Position.Latitude, 0.01);

        var square = new GeoPolygon([[new(0, 0), new(4, 0), new(4, 4), new(0, 4)], [new(1, 1), new(1, 2), new(2, 2), new(1, 1)]]);
        var lines = square.GetBoundaryLines().ToList();
        Assert.HasCount(2, lines);
        Assert.Equal(new GeoPosition(0, 0), lines[0].Positions[^1]);
        Assert.HasCount(5, lines[0].Positions);
        Assert.HasCount(4, lines[1].Positions);
        Assert.Empty(new GeoLineString([new(0, 0), new(1, 1)]).GetBoundaryLines());
        var moved = Assert.IsType<GeoPolygon>(square.Transform(position => position with { Longitude = position.Longitude + 10 }));
        Assert.Equal(new GeoBounds(10, 0, 14, 4), moved.GetBounds());
    }

    [Fact]
    public void ConvexHull()
    {
        #region GeoGeometry_ConvexHull
        // The positions of a few stores: the hull is the polygon of the outer ones
        var stores = new GeoMultiPoint([new(2.35, 48.86), new(2.30, 48.84), new(2.40, 48.88), new(2.33, 48.90), new(2.36, 48.87)]);
        var hull = Assert.IsType<GeoPolygon>(stores.ConvexHull());
        Assert.HasCount(5, hull.Rings[0]); // four corners, and the first one again
        #endregion

        Assert.DoesNotContain(new GeoPosition(2.36, 48.87), hull.Rings[0]);
        Assert.True(GetSignedArea(hull.Rings[0]) > 0);
        Assert.Equal(hull.Rings[0][0], hull.Rings[0][^1]);

        // Positions on a line, a single position, nothing
        Assert.Equal([new GeoPosition(0, 0), new(3, 3)], Assert.IsType<GeoLineString>(new GeoLineString([new(1, 1), new(0, 0), new(3, 3), new(2, 2)]).ConvexHull()).Positions);
        Assert.Equal(new GeoPosition(1, 2), Assert.IsType<GeoPoint>(new GeoMultiPoint([new(1, 2), new(1, 2)]).ConvexHull()).Position);
        Assert.Null(new GeoGeometryCollection([]).ConvexHull());

        // A polygon with a notch, and a collection of parts: the positions on the edges of the hull are not kept
        var notched = new GeoPolygon([[new(0, 0), new(2, 0), new(4, 0), new(4, 4), new(2, 1), new(0, 4), new(0, 0)]]);
        Assert.Equal([new GeoPosition(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 0)], Assert.IsType<GeoPolygon>(notched.ConvexHull()).Rings[0]);
        var collection = new GeoGeometryCollection([new GeoPoint(new(10, 10)), new GeoLineString([new(0, 0), new(10, 0)])]);
        Assert.HasCount(4, Assert.IsType<GeoPolygon>(collection.ConvexHull()).Rings[0]);
    }

    [Fact]
    public void ConvexHull_DuplicatePositions_KeepsFirstOccurrence()
    {
        // The positions with the same longitude and latitude are one position: the first one is kept, with its altitude, measure and time
        var time = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var points = new GeoMultiPoint(
        [
            new(4, 0),
            new(0, 0, 1) { Measure = 10 },
            new(4, 4, 7) { Time = time },
            new(0, 0, 2),
            new(4, 0, 3) { Measure = 5 },
            new(2, 2),
            new(0, 4),
            new(4, 4),
            new(0, 0) { Measure = 20 },
        ]);
        var ring = Assert.IsType<GeoPolygon>(points.ConvexHull()).Rings[0];
        Assert.Equal([new GeoPosition(0, 0, 1) { Measure = 10 }, new(4, 0), new(4, 4, 7) { Time = time }, new(0, 4), new(0, 0, 1) { Measure = 10 }], ring);
        Assert.Equal(10, ring[0].Measure);
        Assert.Null(ring[1].Altitude);
        Assert.Null(ring[1].Measure);
        Assert.Equal(time, ring[2].Time);

        // A single position, and two equal positions
        Assert.Equal(new GeoPosition(1, 2, 3) { Measure = 4 }, Assert.IsType<GeoPoint>(new GeoPoint(new(1, 2, 3) { Measure = 4 }).ConvexHull()).Position);
        var twoEqual = Assert.IsType<GeoPoint>(new GeoMultiPoint([new(1, 2, 5), new(1, 2, 6) { Measure = 1 }]).ConvexHull()).Position;
        Assert.Equal(5, twoEqual.Altitude);
        Assert.Null(twoEqual.Measure);

        // Collinear positions with duplicates: the two ends, as they first appear
        var collinear = Assert.IsType<GeoLineString>(new GeoLineString([new(2, 2, 9), new(3, 3), new(0, 0, 1), new(3, 3, 5), new(0, 0, 2), new(1, 1)]).ConvexHull()).Positions;
        Assert.Equal([new GeoPosition(0, 0, 1), new(3, 3)], collinear);
        Assert.Null(collinear[1].Altitude);
    }

    [Fact]
    public void ConvexHull_SignedZeroAndNaN()
    {
        // -0.0 and 0.0 are the same coordinate: the first one is kept, with its sign
        var negativeFirst = Assert.IsType<GeoPolygon>(new GeoMultiPoint([new(-0.0, 1, 10), new(0.0, 1, 20), new(1, 0), new(1, 2), new(1, -0.0, 30)]).ConvexHull()).Rings[0];
        Assert.Equal([new GeoPosition(0, 1, 10), new(1, 0), new(1, 2), new(0, 1, 10)], negativeFirst);
        Assert.True(double.IsNegative(negativeFirst[0].Longitude));
        Assert.True(double.IsNegative(negativeFirst[^1].Longitude));
        Assert.False(double.IsNegative(negativeFirst[1].Latitude));

        var positiveFirst = Assert.IsType<GeoPolygon>(new GeoMultiPoint([new(0.0, 1, 20), new(1, -0.0, 30), new(-0.0, 1, 10), new(1, 0), new(1, 2)]).ConvexHull()).Rings[0];
        Assert.Equal([new GeoPosition(0, 1, 20), new(1, 0, 30), new(1, 2), new(0, 1, 20)], positiveFirst);
        Assert.False(double.IsNegative(positiveFirst[0].Longitude));
        Assert.True(double.IsNegative(positiveFirst[1].Latitude));

        // NaN equals NaN and sorts before the other values, as Comparer<double>.Default does
        var nan = Assert.IsType<GeoLineString>(new GeoMultiPoint([new(double.NaN, 0, 1), new(0, 0), new(double.NaN, 0, 2)]).ConvexHull()).Positions;
        Assert.HasCount(2, nan);
        Assert.True(double.IsNaN(nan[0].Longitude));
        Assert.Equal(1, nan[0].Altitude);
        Assert.Equal(new GeoPosition(0, 0), nan[1]);
    }

    [Fact]
    public void Distance_Geometries()
    {
        #region GeoGeometry_Distance
        var paris = new GeoPoint(new GeoPosition(2.35, 48.86));
        var route = new GeoLineString([new(-1, 47), new(5, 47.5)]);
        var park = new GeoPolygon([[new(2.2, 48.8), new(2.5, 48.8), new(2.5, 48.95), new(2.2, 48.95), new(2.2, 48.8)]]);

        // The distance on the WGS 84 ellipsoid, in meters, to the nearest position of the line
        Assert.Equal(174_431.755, paris.Distance(route)!.Value, 0.01);

        // 0 for a point inside a polygon
        Assert.Equal(0, paris.Distance(park));
        #endregion

        // Between two positions, as computed by GeographicLib (Karney)
        Assert.Equal(5_551_759.400, new GeoPoint(new(-73.8, 40.6)).Distance(new GeoPoint(new(-0.5, 51.6)))!.Value, 0.001);
        var flindersPeak = new GeoPoint(new(144 + (25 / 60.0) + (29.5244 / 3600), -(37 + (57 / 60.0) + (3.7203 / 3600))));
        var buninyong = new GeoPoint(new(143 + (55 / 60.0) + (35.3839 / 3600), -(37 + (39 / 60.0) + (10.1561 / 3600))));
        Assert.Equal(54_972.271, flindersPeak.Distance(buninyong)!.Value, 0.001);
        Assert.Equal(111_319.491, new GeoPoint(new(0, 0)).Distance(new GeoPoint(new(1, 0)))!.Value, 0.001);

        // A point to a line, two lines, two polygons, a point in the hole of a polygon, a long edge
        Assert.Equal(110_574.389, new GeoPoint(new(0, 1)).Distance(new GeoLineString([new(-1, 0), new(1, 0)]))!.Value, 0.001);
        Assert.Equal(149_139.944, new GeoLineString([new(0, 0), new(1, 1)]).Distance(new GeoLineString([new(2, 0), new(3, 2)]))!.Value, 0.01);
        var first = new GeoPolygon([[new(10, 50), new(11, 50), new(11, 51), new(10, 51), new(10, 50)]]);
        var second = new GeoPolygon([[new(11.5, 50.2), new(12, 50.2), new(12, 50.8), new(11.5, 50.8), new(11.5, 50.2)]]);
        Assert.Equal(35_249.248, first.Distance(second)!.Value, 0.01);
        Assert.Equal(35_249.248, new GeoMultiPolygon([second]).Distance(new GeoGeometryCollection([first]))!.Value, 0.01);
        var withHole = new GeoPolygon([[new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 0)], [new(1, 1), new(1, 3), new(3, 3), new(3, 1), new(1, 1)]]);
        Assert.Equal(55_288.419, new GeoPoint(new(2, 2.5)).Distance(withHole)!.Value, 0.01);
        Assert.Equal(1_929_130.373, new GeoPoint(new(10, 60)).Distance(new GeoLineString([new(-20, 40), new(40, 45)]))!.Value, 0.01);

        // The geometries meet: lines that cross or touch, a line inside a polygon, a polygon inside another one
        Assert.Equal(0, new GeoLineString([new(0, 0), new(2, 2)]).Distance(new GeoLineString([new(0, 2), new(2, 0)])));
        Assert.Equal(0, new GeoLineString([new(0, 0), new(2, 0)]).Distance(new GeoLineString([new(2, 0), new(3, 1)])));
        Assert.Equal(0, new GeoLineString([new(10.2, 50.2), new(10.5, 50.5)]).Distance(first));
        Assert.Equal(0, first.Distance(new GeoPolygon([[new(10.2, 50.2), new(10.5, 50.2), new(10.5, 50.5), new(10.2, 50.2)]])));
        Assert.Equal(0, paris.Distance(paris));

        // Empty geometries
        Assert.Null(paris.Distance(new GeoMultiPoint([])));
        Assert.Null(new GeoGeometryCollection([]).Distance(paris));
        Assert.Throws<ArgumentNullException>("other", () => paris.Distance(null!));
    }

    [Fact]
    public void Buffer_Point()
    {
        #region GeoGeometry_Buffer
        // A geofence: the area within 500 meters of a position
        var store = new GeoPoint(new GeoPosition(2.35, 48.86));
        var geofence = Assert.IsType<GeoPolygon>(store.Buffer(500));
        Assert.True(geofence.Contains(new GeoPosition(2.354, 48.86)));  // about 290 meters east
        Assert.False(geofence.Contains(new GeoPosition(2.36, 48.86)));  // about 730 meters east

        // A corridor of 1 kilometer on each side of a route, with flat ends
        var route = new GeoLineString([new(2.35, 48.86), new(2.45, 48.90), new(2.55, 48.88)]);
        var corridor = route.Buffer(1_000, new GeoBufferOptions { EndCapStyle = GeoBufferEndCapStyle.Flat });
        #endregion

        // The vertices of the circle are at the distance, on the ellipsoid, up to the grid of the result (about a centimeter)
        Assert.HasCount(33, geofence.Rings[0]);
        Assert.All(geofence.Rings[0], position => Assert.Equal(500, store.Distance(new GeoPoint(position))!.Value, 0.02));
        Assert.True(GetSignedArea(geofence.Rings[0]) > 0);
        Assert.HasCount(17, Assert.IsType<GeoPolygon>(store.Buffer(500, new GeoBufferOptions { SegmentsPerQuarterCircle = 4 })).Rings[0]);

        // Two circles that overlap become one polygon, and two that do not a multi-polygon
        Assert.IsType<GeoPolygon>(new GeoMultiPoint([new(0, 0), new(0.01, 0)]).Buffer(1_000));
        Assert.HasCount(2, Assert.IsType<GeoMultiPolygon>(new GeoMultiPoint([new(0, 0), new(0.1, 0)]).Buffer(1_000)).Polygons);

        AssertBufferDistance(route, Assert.IsType<GeoPolygon>(corridor), 1_000);

        // A point or a line has no buffer for a distance of 0 or less
        Assert.Null(store.Buffer(0));
        Assert.Null(store.Buffer(-10));
        Assert.Null(route.Buffer(-10));
        Assert.Throws<ArgumentOutOfRangeException>("distance", () => store.Buffer(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>("distance", () => store.Buffer(double.PositiveInfinity));
    }

    [Theory]
    [InlineData(GeoBufferJoinStyle.Round, GeoBufferEndCapStyle.Round)]
    [InlineData(GeoBufferJoinStyle.Bevel, GeoBufferEndCapStyle.Flat)]
    [InlineData(GeoBufferJoinStyle.Miter, GeoBufferEndCapStyle.Square)]
    public void Buffer_Line(GeoBufferJoinStyle joinStyle, GeoBufferEndCapStyle endCapStyle)
    {
        // A route with a sharp turn and a long edge that is cut in pieces
        var route = new GeoLineString([new(5, 45), new(5.2, 45.05), new(5.1, 45.1), new(6.5, 46)]);
        var options = new GeoBufferOptions { JoinStyle = joinStyle, EndCapStyle = endCapStyle };
        var buffer = Assert.IsType<GeoPolygon>(route.Buffer(2_000, options));

        Assert.Single(buffer.Rings);
        Assert.Equal(0, route.Distance(buffer));
        if (joinStyle is GeoBufferJoinStyle.Round)
        {
            AssertBufferDistance(route, buffer, 2_000);
        }

        // Inside where the line is closer than the distance, around the long edge
        for (var longitude = 5.5; longitude <= 6; longitude += 0.01)
        {
            for (var latitude = 45.3; latitude <= 45.8; latitude += 0.01)
            {
                var position = new GeoPosition(longitude, latitude);
                var distance = route.Distance(new GeoPoint(position))!.Value;
                if (Math.Abs(distance - 2_000) > 50)
                {
                    Assert.Equal(distance < 2_000, buffer.Contains(position));
                }
            }
        }

        // The round and square caps go beyond the start of the line, the flat cap does not
        var beyond = new GeoPosition(5 - (1_500 / 78_850.0), 45);
        Assert.Equal(endCapStyle is not GeoBufferEndCapStyle.Flat, buffer.Contains(beyond));
    }

    [Fact]
    public void Buffer_Polygon()
    {
        var square = new GeoPolygon([[new(0, 0), new(1, 0), new(1, 1), new(0, 1), new(0, 0)]]);
        var squareArea = GetArea(square);

        // Grown: the square and a band of 10 kilometers around it
        var grown = Assert.IsType<GeoPolygon>(square.Buffer(10_000));
        Assert.Single(grown.Rings);
        Assert.True(GetArea(grown) > squareArea);
        Assert.Equal(10_000, new GeoPoint(new(0.5, 0)).Distance(new GeoLineString(grown.Rings[0]))!.Value, 30.0);
        Assert.InRange(new GeoPoint(new(1, 1)).Distance(new GeoLineString(grown.Rings[0]))!.Value, (10_000 * Math.Cos(Math.PI / 32)) - 1, 10_000); // the chords of the arc

        // Mitered: the corners stay square
        var mitered = Assert.IsType<GeoPolygon>(square.Buffer(10_000, new GeoBufferOptions { JoinStyle = GeoBufferJoinStyle.Miter }));
        Assert.Equal(-10_000 / 110_574.0, mitered.GetBounds()!.Value.South, 1e-4);
        Assert.True(mitered.Contains(new GeoPosition(1.085, 1.085)));
        Assert.False(grown.Contains(new GeoPosition(1.085, 1.085)));

        // Shrunk: the square without a band of 10 kilometers along its edges, then nothing
        var shrunk = Assert.IsType<GeoPolygon>(square.Buffer(-10_000));
        Assert.True(GetArea(shrunk) < squareArea);
        Assert.Equal(10_000, new GeoPoint(new(0.5, 0)).Distance(new GeoLineString(shrunk.Rings[0]))!.Value, 30.0);
        Assert.Null(square.Buffer(-60_000));

        // A hole grows smaller when the polygon grows, and disappears
        var withHole = new GeoPolygon([[new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 0)], [new(1, 1), new(1, 3), new(3, 3), new(3, 1), new(1, 1)]]);
        Assert.HasCount(2, Assert.IsType<GeoPolygon>(withHole.Buffer(10_000)).Rings);
        Assert.Single(Assert.IsType<GeoPolygon>(withHole.Buffer(150_000)).Rings);

        // A distance of 0 repairs the polygon; a collection unites its polygons, lines and points
        Assert.Equal(squareArea, GetArea(square.Buffer(0)!), 1e-9);
        var collection = new GeoGeometryCollection([square, new GeoLineString([new(1, 0.5), new(2, 0.5)]), new GeoPoint(new(3, 0.5))]);
        Assert.HasCount(2, Assert.IsType<GeoMultiPolygon>(collection.Buffer(5_000)).Polygons);
        Assert.Equal(squareArea, GetArea(collection.Buffer(0)!), 1e-9);
    }

    [Fact]
    public void BufferOptions()
    {
        var options = new GeoBufferOptions();
        Assert.Equal(8, options.SegmentsPerQuarterCircle);
        Assert.Equal(GeoBufferJoinStyle.Round, options.JoinStyle);
        Assert.Equal(GeoBufferEndCapStyle.Round, options.EndCapStyle);
        Assert.Equal(5, options.MiterLimit);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => options.SegmentsPerQuarterCircle = 0);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => options.SegmentsPerQuarterCircle = 1001);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => options.MiterLimit = 0.5);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => options.MiterLimit = double.NaN);
    }

    [Fact]
    public void Operations_Countries_DistanceAndHull()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "countries-110m.geojson");
        var countries = GeoJson.Parse(File.ReadAllText(path)).DistinctBy(country => country.Properties["name"]).ToDictionary(country => (string)country.Properties["name"]!, country => country.Geometry!);

        // Neighbors touch; the Strait of Gibraltar is about 14 kilometers wide, but the 1:110m coastlines are simplified
        Assert.Equal(0, countries["France"].Distance(countries["Germany"]));
        Assert.Equal(0, countries["France"].Distance(countries["Spain"]));
        Assert.Equal(26_000, countries["Spain"].Distance(countries["Morocco"])!.Value, 13_000.0);
        Assert.True(countries["Russia"].Distance(countries["Canada"]) > 0);

        // A band of 20 kilometers around France, and France without a band of 20 kilometers along its borders
        var france = countries["France"].MakeValid();
        var grown = france.Buffer(20_000)!;
        var shrunk = france.Buffer(-20_000)!;
        Assert.True(GetArea(grown) > GetArea(france));
        Assert.True(GetArea(shrunk) < GetArea(france));
        Assert.Null(france.Difference(grown));
        Assert.Null(shrunk.Difference(france));
        AssertBufferDistance(france, Assert.IsType<GeoMultiPolygon>(grown), 20_000);

        foreach (var geometry in countries.Values)
        {
            var hull = Assert.IsType<GeoPolygon>(geometry.ConvexHull());
            Assert.True(GetArea(hull) >= GetArea(geometry.MakeValid()) - 1e-9);
        }
    }

    private static void AssertBufferDistance(GeoGeometry geometry, GeoGeometry buffer, double distance)
    {
        // The vertices of the buffer are at the distance, or a little closer where the chords of the arcs meet; the ends of a line with flat ends are on the buffer
        var positions = geometry.GetPositions().ToHashSet();
        foreach (var position in buffer.GetPositions().Where(position => !positions.Contains(position)))
        {
            var actual = geometry.Distance(new GeoPoint(position))!.Value;
            Assert.InRange(actual, distance * 0.98, distance + 1);
        }
    }

    [Fact]
    public void Operations_Countries()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "countries-110m.geojson");
        var countries = GeoJson.Parse(File.ReadAllText(path));
        var europe = new GeoBounds(West: -12, South: 35, East: 34, North: 62);
        foreach (var country in countries)
        {
            var geometry = country.Geometry!;
            var repaired = geometry.MakeValid();

            // The ring of Sudan crosses itself near (24.2, 8.7): the repaired area counts the loop it makes
            if (country.Properties["name"] is not "Sudan")
            {
                Assert.Equal(GetArea(geometry), GetArea(repaired), 1e-3);
            }

            Assert.Equal(GetArea(repaired), GetArea(repaired.MakeValid()), 1e-9);

            // The parts of a country in and out of a box make the whole country
            if (repaired.Clip(europe) is { } inside)
            {
                var outside = repaired.Difference(new GeoPolygon([[new(europe.West, europe.South), new(europe.East, europe.South), new(europe.East, europe.North), new(europe.West, europe.North)]]));
                Assert.Equal(GetArea(repaired), GetArea(inside) + (outside is null ? 0 : GetArea(outside)), 1e-3);
            }

            Assert.NotNull(repaired.Simplify(0.01));
        }
    }

    [Fact]
    public void Antimeridian_Fiji()
    {
        #region GeoGeometry_SplitAtAntimeridian
        // Fiji, as a ring whose edges cross the 180th meridian
        var fiji = new GeoPolygon([[new(177, -19), new(-178, -19), new(-178, -16), new(177, -16), new(177, -19)]]);
        Assert.True(fiji.CrossesAntimeridian);

        // Split along the 180th meridian, as RFC 7946 wants it: a polygon on each side
        var split = Assert.IsType<GeoMultiPolygon>(fiji.SplitAtAntimeridian());
        Assert.Equal(new GeoBounds(177, -19, 180, -16), split.Polygons[0].GetBounds());
        Assert.Equal(new GeoBounds(-180, -19, -178, -16), split.Polygons[1].GetBounds());
        Assert.True(split.Contains(new GeoPosition(Longitude: 179, Latitude: -17)));
        Assert.False(split.CrossesAntimeridian);

        // The box of the parts crosses the 180th meridian: its west side is east of its east side
        var bounds = split.GetBounds(GeoEdgeType.Geodesic)!.Value;
        Assert.True(bounds.CrossesAntimeridian());
        Assert.Equal((177, -178), (bounds.West, bounds.East));
        Assert.True(bounds.Contains(new GeoPosition(Longitude: -179, Latitude: -17)));
        #endregion

        // Straight in degrees, the edges of the ring go the long way: the polygon is the rest of the band
        Assert.False(fiji.Contains(new GeoPosition(179, -17)));
        Assert.True(fiji.Contains(new GeoPosition(0, -17)));
        Assert.Equal(new GeoBounds(-178, -19, 177, -16), fiji.GetBounds());

        // As great circles, the edges cross the 180th meridian, and the southern one bends toward the South Pole
        Assert.True(fiji.Contains(new GeoPosition(179, -17), GeoEdgeType.Geodesic));
        Assert.True(fiji.Contains(new GeoPosition(-178.5, -17), GeoEdgeType.Geodesic));
        Assert.False(fiji.Contains(new GeoPosition(0, -17), GeoEdgeType.Geodesic));
        var geodesicBounds = fiji.GetBounds(GeoEdgeType.Geodesic)!.Value;
        Assert.Equal((177, -178, -16), (geodesicBounds.West, geodesicBounds.East, geodesicBounds.North));
        Assert.True(geodesicBounds.South < -19);

        // The label is on the islands, not on the other side of the world
        var (longitude, latitude, _) = fiji.LabelPosition!.Value;
        Assert.Equal(179.5, longitude, 1e-9);
        Assert.Equal(-17.5, latitude, 1e-9);
        Assert.Equal(178.5, split.LabelPosition!.Value.Longitude, 1e-9);

        // Clip to a box that crosses the 180th meridian: a part on each side
        var clipped = Assert.IsType<GeoMultiPolygon>(split.Clip(new GeoBounds(178, -18, -179, -17)));
        Assert.Equal([new GeoBounds(178, -18, 180, -17), new GeoBounds(-180, -18, -179, -17)], clipped.Polygons.Select(polygon => polygon.GetBounds()!.Value));
        Assert.Same(split.Polygons[0], split.Polygons[0].Clip(new GeoBounds(170, -20, -170, -10)));
        Assert.Null(split.Clip(new GeoBounds(170, 0, -170, 10)));
        Assert.Throws<ArgumentException>("bounds", () => split.Clip(new GeoBounds(178, -17, -179, -18)));
    }

    [Fact]
    public void Antimeridian_Chukotka()
    {
        // A part of Russia that crosses the 180th meridian
        var chukotka = new GeoPolygon([[new(160, 60), new(-170, 60), new(-170, 70), new(160, 70), new(160, 60)]]);
        var anadyr = new GeoPosition(177.5, 64.7);
        var lavrentiya = new GeoPosition(-171, 65.6);
        Assert.True(chukotka.Contains(anadyr, GeoEdgeType.Geodesic));
        Assert.True(chukotka.Contains(lavrentiya, GeoEdgeType.Geodesic));
        Assert.False(chukotka.Contains(new GeoPosition(0, 65), GeoEdgeType.Geodesic));
        Assert.False(chukotka.Contains(lavrentiya));
        Assert.True(new GeoMultiPolygon([chukotka]).Contains(lavrentiya, GeoEdgeType.Geodesic));

        var split = Assert.IsType<GeoMultiPolygon>(chukotka.SplitAtAntimeridian());
        Assert.True(split.Contains(anadyr));
        Assert.True(split.Contains(lavrentiya));
        Assert.False(split.Contains(new GeoPosition(0, 65)));

        var (longitude, latitude, _) = chukotka.LabelPosition!.Value;
        Assert.Equal(175, longitude, 1e-9);
        Assert.Equal(65, latitude, 1e-9);

        // A hole on the other side of the 180th meridian stays in its polygon
        var withHole = new GeoPolygon(
        [
            [new(160, 60), new(-170, 60), new(-170, 70), new(160, 70), new(160, 60)],
            [new(-175, 62), new(-172, 62), new(-172, 64), new(-175, 64), new(-175, 62)],
        ]);
        var splitWithHole = withHole.SplitAtAntimeridian();
        Assert.False(Assert.IsType<GeoMultiPolygon>(splitWithHole).Contains(new GeoPosition(-173, 63)));
        Assert.True(((GeoMultiPolygon)splitWithHole).Contains(new GeoPosition(-171, 63)));
    }

    [Fact]
    public void Antimeridian_Route()
    {
        #region Geo_GeodesicBounds
        var tokyo = new GeoPosition(Longitude: 139.69, Latitude: 35.69);
        var sanFrancisco = new GeoPosition(Longitude: -122.42, Latitude: 37.77);
        var route = new GeoLineString([tokyo, sanFrancisco]);

        // Straight in degrees, the edge goes the long way, over Asia, Europe and the Atlantic
        Assert.Equal(new GeoBounds(-122.42, 35.69, 139.69, 37.77), route.GetBounds());

        // As a great circle, it crosses the Pacific and goes north of both cities
        var bounds = route.GetBounds(GeoEdgeType.Geodesic)!.Value;
        Assert.True(bounds.CrossesAntimeridian());
        Assert.Equal((139.69, -122.42), (bounds.West, bounds.East));
        Assert.Equal(48.7, bounds.North, 1);
        #endregion

        Assert.True(route.CrossesAntimeridian);
        Assert.Equal(35.69, bounds.South);

        // Split, the route ends and starts again on the 180th meridian
        var split = Assert.IsType<GeoMultiLineString>(route.SplitAtAntimeridian());
        Assert.HasCount(2, split.LineStrings);
        var (east, west) = (split.LineStrings[0].Positions, split.LineStrings[1].Positions);
        Assert.Equal(tokyo, east[0]);
        Assert.Equal(180, east[^1].Longitude);
        Assert.Equal(-180, west[0].Longitude);
        Assert.Equal(sanFrancisco, west[^1]);
        Assert.Equal(east[^1].Latitude, west[0].Latitude);
        Assert.Equal(36.5465, west[0].Latitude, 4);
        var splitBounds = split.GetBounds(GeoEdgeType.Geodesic)!.Value;
        Assert.Equal((139.69, 35.69, -122.42), (splitBounds.West, splitBounds.South, splitBounds.East));

        // Clipped to a box around the Pacific: the two parts
        Assert.HasCount(2, Assert.IsType<GeoMultiLineString>(split.Clip(new GeoBounds(170, 30, -170, 50))).LineStrings);

        // The label is over the Pacific
        var (longitude, latitude, _) = route.LabelPosition!.Value;
        Assert.Equal(-171.365, longitude, 1e-9);
        Assert.Equal(36.73, latitude, 1e-9);
        Assert.InRange(split.LabelPosition!.Value.Longitude, -180, -170);

        // The box of the cities of the features
        GeoFeatureCollection features = [new GeoFeature(new GeoPoint(tokyo)), new GeoFeature(geometry: null), new GeoFeature(new GeoPoint(sanFrancisco))];
        Assert.Equal(new GeoBounds(139.69, 35.69, -122.42, 37.77), features.GetBounds(GeoEdgeType.Geodesic));
        Assert.Equal(new GeoBounds(-122.42, 35.69, 139.69, 37.77), features.GetBounds(GeoEdgeType.Planar));
        Assert.Null(new GeoFeatureCollection().GetBounds(GeoEdgeType.Geodesic));
        Assert.Throws<ArgumentOutOfRangeException>("edgeType", () => features.GetBounds((GeoEdgeType)2));
    }

    [Fact]
    public void Antimeridian_SplitLinesAndPoints()
    {
        // The positions where a line crosses the meridian are interpolated, altitudes included
        var line = new GeoLineString([new(170, 0, 100), new(-170, 10, 200), new(-160, 10)]);
        var split = Assert.IsType<GeoMultiLineString>(line.SplitAtAntimeridian());
        Assert.Equal([new GeoPosition(170, 0, 100), new(180, 5, 150)], split.LineStrings[0].Positions);
        Assert.Equal([new GeoPosition(-180, 5, 150), new(-170, 10, 200), new(-160, 10)], split.LineStrings[1].Positions);

        // And the measures and times
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var track = Assert.IsType<GeoMultiLineString>(new GeoLineString([new(170, 0) { Measure = 10, Time = start }, new(-170, 0) { Measure = 20, Time = start.AddHours(2) }]).SplitAtAntimeridian());
        var crossing = track.LineStrings[0].Positions[^1];
        Assert.Equal(15, crossing.Measure);
        Assert.Equal(start.AddHours(1), crossing.Time);
        Assert.Equal(crossing with { Longitude = -180 }, track.LineStrings[1].Positions[0]);
        Assert.Null(split.LineStrings[0].Positions[^1].Measure);

        // A line that crosses the meridian twice, and one that touches it
        var twice = Assert.IsType<GeoMultiLineString>(new GeoLineString([new(170, 0), new(-170, 0), new(170, 2)]).SplitAtAntimeridian());
        Assert.HasCount(3, twice.LineStrings);
        var touching = new GeoLineString([new(170, 0), new(180, 0), new(180, 1), new(170, 1)]);
        Assert.Same(touching, touching.SplitAtAntimeridian());
        var crossingAtVertex = Assert.IsType<GeoMultiLineString>(new GeoLineString([new(170, 0), new(180, 0), new(-170, 0)]).SplitAtAntimeridian());
        Assert.Equal([new GeoPosition(170, 0), new(180, 0)], crossingAtVertex.LineStrings[0].Positions);
        Assert.Equal([new GeoPosition(-180, 0), new(-170, 0)], crossingAtVertex.LineStrings[1].Positions);

        // The longitudes past 180 move around the world
        var beyond = Assert.IsType<GeoMultiLineString>(new GeoLineString([new(175, 0), new(185, 0)]).SplitAtAntimeridian());
        Assert.Equal([new GeoPosition(-180, 0), new(-175, 0)], beyond.LineStrings[1].Positions);
        Assert.Equal(new GeoPosition(-170, 5), Assert.IsType<GeoPoint>(new GeoPoint(new(190, 5)).SplitAtAntimeridian()).Position);
        Assert.Equal([new GeoPosition(-170, 5), new(10, 5)], Assert.IsType<GeoMultiPoint>(new GeoMultiPoint([new(190, 5), new(10, 5)]).SplitAtAntimeridian()).Positions);
        Assert.Equal([new GeoPosition(-170, 5)], Assert.IsType<GeoLineString>(new GeoLineString([new(190, 5)]).SplitAtAntimeridian()).Positions);

        // The geometries that do not cross the meridian are returned as they are, a box around the whole world included
        var world = new GeoPolygon([[new(-180, -90), new(180, -90), new(180, 90), new(-180, 90), new(-180, -90)]]);
        Assert.False(world.CrossesAntimeridian);
        Assert.Same(world, world.SplitAtAntimeridian());
        GeoGeometry[] unchanged = [new GeoPoint(new(10, 10)), new GeoMultiPoint([new(10, 10)]), new GeoMultiLineString([touching]), new GeoMultiPolygon([world]), new GeoGeometryCollection([world])];
        foreach (var geometry in unchanged)
        {
            Assert.Same(geometry, geometry.SplitAtAntimeridian());
        }

        var multiLineString = Assert.IsType<GeoMultiLineString>(new GeoMultiLineString([touching, line]).SplitAtAntimeridian());
        Assert.HasCount(3, multiLineString.LineStrings);
        var multiPolygon = Assert.IsType<GeoMultiPolygon>(new GeoMultiPolygon([world, new GeoPolygon([[new(177, -19), new(-178, -19), new(-178, -16), new(177, -16)]])]).SplitAtAntimeridian());
        Assert.HasCount(3, multiPolygon.Polygons);
        Assert.Same(world, multiPolygon.Polygons[0]);
        var collection = Assert.IsType<GeoGeometryCollection>(new GeoGeometryCollection([new GeoPoint(new(10, 10)), line]).SplitAtAntimeridian());
        Assert.IsType<GeoMultiLineString>(collection.Geometries[1]);

        // Clip to a box that crosses the 180th meridian
        var points = new GeoMultiPoint([new(175, 0), new(-175, 0), new(0, 0)]);
        Assert.Equal([new GeoPosition(175, 0), new(-175, 0)], Assert.IsType<GeoMultiPoint>(points.Clip(new GeoBounds(170, -10, -170, 10))).Positions);
        var point = new GeoPoint(new(175, 0));
        Assert.Same(point, point.Clip(new GeoBounds(170, -10, -170, 10)));
        Assert.IsType<GeoGeometryCollection>(new GeoGeometryCollection([point, new GeoLineString([new(-175, 0), new(-172, 0)])]).Clip(new GeoBounds(170, -10, -170, 10)));
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void Union_KeepsTheSidesOfTheBoxes()
    {
        var box = new GeoBounds(178.6, -1, -178, 1);
        Assert.Equal(box, box.Union(box));
        Assert.Equal(new GeoBounds(170, -1, -178, 1), box.Union(new GeoBounds(170, 0, 175, 0)));

        var random = new Random(1);
        for (var i = 0; i < 20_000; i++)
        {
            var (a, b) = (NextBox(), NextBox());
            Assert.Equal(a, a.Union(a));
            var union = a.Union(b);
            Assert.Equal(union, b.Union(a));
            foreach (var bounds in new[] { a, b })
            {
                Assert.True(union.Contains(new GeoPosition(bounds.West, bounds.South)) && union.Contains(new GeoPosition(bounds.East, bounds.North)), $"{a} {b} {union}");
            }
        }

        GeoBounds NextBox()
        {
            var south = random.Next(-90, 90);
            return new(NextLongitude(), south, NextLongitude(), random.Next(south, 91));
        }

        double NextLongitude() => random.Next(8) is 0 ? 180 * ((random.Next(2) * 2) - 1) : Math.Round((random.NextDouble() * 360) - 180, 3, MidpointRounding.ToEven);
    }

    [Fact]
    public void GetBounds_Geodesic_KeepsTheLongitudesOfTheVertices()
    {
        var bounds = new GeoLineString([new(177.1, -18), new(-178.3, -17)]).GetBounds(GeoEdgeType.Geodesic)!.Value;
        Assert.Equal((177.1, -178.3), (bounds.West, bounds.East));

        // The two sides of the 180th meridian are the same longitude
        var meridian = new GeoLineString([new(-180, 0), new(180, 10)]).GetBounds(GeoEdgeType.Geodesic)!.Value;
        Assert.Equal(meridian.West, meridian.East);
        Assert.Equal(new GeoBounds(170, 0, 180, 0), new GeoMultiPoint([new(170, 0), new(-180, 0)]).GetBounds(GeoEdgeType.Geodesic));
        Assert.Equal(new GeoBounds(-180, 0, -170, 0), new GeoMultiPoint([new(-170, 0), new(180, 0)]).GetBounds(GeoEdgeType.Geodesic));
    }

    [Fact]
    public void Geodesic_EdgeOverAPole()
    {
        // Half of the cap north of 80°: the edge from (180, 80) to (0, 80) goes over the pole
        GeoPosition[] ring = [new(0, 80), new(90, 80), new(180, 80), new(0, 80)];
        foreach (var positions in new[] { ring, [.. ring.Reverse()], [.. ring[..3], new(0, 90), ring[0]] })
        {
            var half = new GeoPolygon([positions]);
            Assert.True(half.Contains(new(90, 85), GeoEdgeType.Geodesic));
            Assert.False(half.Contains(new(-90, 85), GeoEdgeType.Geodesic));
            Assert.False(half.Contains(new(0, 0), GeoEdgeType.Geodesic));
            var bounds = half.GetBounds(GeoEdgeType.Geodesic)!.Value;
            Assert.Equal((0.0, 80.0, 180.0, 90.0), (bounds.West, Math.Round(bounds.South, 9, MidpointRounding.ToEven), bounds.East, bounds.North));
        }

        Assert.Equal(-90, new GeoLineString([new(-170, -70), new(10, -60)]).GetBounds(GeoEdgeType.Geodesic)!.Value.South);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void Geodesic_EdgeOverAPole_Random()
    {
        var random = new Random(1);
        for (var i = 0; i < 5000; i++)
        {
            // Whole coordinates, with an edge between opposite meridians
            var longitude = random.Next(-180, 1);
            List<GeoPosition> ring = [new(longitude, random.Next(-89, 90)), new(longitude + 180, random.Next(-89, 90))];
            for (var j = random.Next(1, 4); j > 0; j--)
            {
                ring.Add(new(random.Next(-180, 181), random.Next(-89, 90)));
            }

            var polygon = new GeoPolygon([ring]);
            var reversed = new GeoPolygon([Enumerable.Reverse(ring)]);
            var pole = ring[0].Latitude + ring[1].Latitude >= 0 ? 90 : -90;
            var explicitPole = new GeoPolygon([[ring[0], new(0, pole), .. ring[1..]]]);
            Assert.Equal(explicitPole.GetBounds(GeoEdgeType.Geodesic), polygon.GetBounds(GeoEdgeType.Geodesic));
            Assert.Equal(explicitPole.GetBounds(GeoEdgeType.Geodesic), reversed.GetBounds(GeoEdgeType.Geodesic));
            for (var j = 0; j < 10; j++)
            {
                var position = new GeoPosition(random.Next(-180, 180) + 0.5, random.Next(-90, 90) + 0.5);
                var expected = explicitPole.Contains(position, GeoEdgeType.Geodesic);
                Assert.True(expected == polygon.Contains(position, GeoEdgeType.Geodesic) && expected == reversed.Contains(position, GeoEdgeType.Geodesic), $"{string.Join(", ", ring)} {position}");
            }
        }
    }

    [Fact]
    public void Geodesic_ContainsAndBounds()
    {
        #region Geo_GeodesicContains
        var polygon = new GeoPolygon([[new(-60, 70), new(60, 70), new(60, 80), new(-60, 80), new(-60, 70)]]);

        // Straight in degrees, the edges follow the parallels 70 and 80
        Assert.True(polygon.Contains(new GeoPosition(Longitude: 0, Latitude: 75)));
        Assert.False(polygon.Contains(new GeoPosition(Longitude: 0, Latitude: 82)));

        // As great circles, they bend toward the North Pole: the southern edge passes at 79.7° on the meridian 0
        Assert.False(polygon.Contains(new GeoPosition(Longitude: 0, Latitude: 75), GeoEdgeType.Geodesic));
        Assert.True(polygon.Contains(new GeoPosition(Longitude: 0, Latitude: 82), GeoEdgeType.Geodesic));
        #endregion

        Assert.True(polygon.Contains(new GeoPosition(0, 79.5)));
        Assert.True(polygon.Contains(new GeoPosition(0, 79.9), GeoEdgeType.Geodesic));
        Assert.False(polygon.Contains(new GeoPosition(0, 79.5), GeoEdgeType.Geodesic));
        Assert.True(polygon.Contains(new GeoPosition(0, 75), GeoEdgeType.Planar));
        Assert.Throws<ArgumentOutOfRangeException>("edgeType", () => polygon.Contains(new GeoPosition(0, 75), (GeoEdgeType)2));
        Assert.Throws<ArgumentOutOfRangeException>("edgeType", () => new GeoMultiPolygon([]).Contains(new GeoPosition(0, 75), (GeoEdgeType)2));

        var bounds = polygon.GetBounds(GeoEdgeType.Geodesic)!.Value;
        Assert.Equal((-60, 70, 60), (bounds.West, bounds.South, bounds.East));
        Assert.Equal(84.96, bounds.North, 2);
        Assert.Equal(polygon.GetBounds(), polygon.GetBounds(GeoEdgeType.Planar));
        Assert.Throws<ArgumentOutOfRangeException>("edgeType", () => polygon.GetBounds((GeoEdgeType)2));
        Assert.Null(new GeoMultiPolygon([]).GetBounds(GeoEdgeType.Geodesic));

        // Near the equator and for short edges, both give the same answer
        var square = new GeoPolygon([[new(0, 0), new(10, 0), new(10, 10), new(0, 10), new(0, 0)], [new(4, 4), new(6, 4), new(6, 6), new(4, 6), new(4, 4)]]);
        foreach (var position in new GeoPosition[] { new(2, 2), new(5, 5), new(12, 5), new(5, -1), new(-170, 5), new(9.9, 9.5) })
        {
            Assert.Equal(square.Contains(position), square.Contains(position, GeoEdgeType.Geodesic));
        }

        // A ring that goes around the South Pole contains it, whatever its direction
        GeoPosition[] coast = [new(0, -70), new(90, -70), new(180, -70), new(-90, -70), new(0, -70)];
        foreach (var ring in new[] { coast, coast.Reverse().ToArray() })
        {
            var antarctica = new GeoPolygon([ring]);
            Assert.True(antarctica.Contains(new GeoPosition(0, -80), GeoEdgeType.Geodesic));
            Assert.True(antarctica.Contains(new GeoPosition(-135, -89.9), GeoEdgeType.Geodesic));
            Assert.False(antarctica.Contains(new GeoPosition(45, -60), GeoEdgeType.Geodesic));
            Assert.False(antarctica.Contains(new GeoPosition(45, -73), GeoEdgeType.Geodesic)); // the edges bend toward the pole
            Assert.Equal(new GeoBounds(-180, -90, 180, -70), antarctica.GetBounds(GeoEdgeType.Geodesic));

            // One polygon, from -180 to 180 and closed through the pole there
            var split = Assert.IsType<GeoPolygon>(antarctica.SplitAtAntimeridian());
            Assert.Single(split.Rings);
            Assert.True(split.Contains(new GeoPosition(45, -80)));
            Assert.True(split.Contains(new GeoPosition(-45, -80)));
            Assert.False(split.Contains(new GeoPosition(45, -60)));
            Assert.Equal(new GeoBounds(-180, -90, 180, -70), split.GetBounds());
        }

        // A ring around the North Pole
        var arctic = new GeoPolygon([[new(0, 80), new(120, 80), new(-120, 80)]]);
        Assert.True(arctic.Contains(new GeoPosition(50, 89), GeoEdgeType.Geodesic));
        Assert.False(arctic.Contains(new GeoPosition(50, 70), GeoEdgeType.Geodesic));
        Assert.Equal(new GeoBounds(-180, 80, 180, 90), arctic.GetBounds(GeoEdgeType.Geodesic));
    }

    [Fact]
    public void Geodesic_Countries()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "countries-110m.geojson");
        var countries = GeoJson.Parse(File.ReadAllText(path)).ToDictionary(country => (string)country.Properties["name"]!, country => country.Geometry!, StringComparer.Ordinal);

        // Natural Earth splits the countries along the 180th meridian, as RFC 7946 wants it
        foreach (var geometry in countries.Values)
        {
            Assert.False(geometry.CrossesAntimeridian);
            Assert.Same(geometry, geometry.SplitAtAntimeridian());
        }

        // The geodesic box of the parts of Fiji and of Russia crosses the 180th meridian
        var fiji = countries["Fiji"].GetBounds(GeoEdgeType.Geodesic)!.Value;
        Assert.True(fiji.CrossesAntimeridian());
        Assert.InRange(fiji.West, 175, 180);
        Assert.InRange(fiji.East, -180, -178);
        var russia = countries["Russia"].GetBounds(GeoEdgeType.Geodesic)!.Value;
        Assert.True(russia.CrossesAntimeridian());
        Assert.InRange(russia.West, 19, 20);
        Assert.InRange(russia.East, -171, -168);
        Assert.Equal(new GeoBounds(-180, -90, 180, 90), GetBoundsWithoutNorth(countries["Antarctica"]));

        // The other countries do not cross it
        var france = countries["France"];
        Assert.False(france.GetBounds(GeoEdgeType.Geodesic)!.Value.CrossesAntimeridian());

        // The country of a few cities
        AssertCountry("France", new GeoPosition(2.35, 48.86));
        AssertCountry("Russia", new GeoPosition(177.5, 64.7));
        AssertCountry("Fiji", new GeoPosition(178.44, -18.14));
        AssertCountry("Antarctica", new GeoPosition(106.8, -78.46));
        AssertCountry("Antarctica", new GeoPosition(-135, -89.9));
        AssertCountry("Brazil", new GeoPosition(-47.88, -15.79));

        void AssertCountry(string name, GeoPosition position)
        {
            var found = countries.Where(country => country.Value switch
            {
                GeoPolygon polygon => polygon.Contains(position, GeoEdgeType.Geodesic),
                GeoMultiPolygon multiPolygon => multiPolygon.Contains(position, GeoEdgeType.Geodesic),
                _ => false,
            }).Select(country => country.Key).ToArray();
            Assert.Equal([name], found);
        }

        static GeoBounds GetBoundsWithoutNorth(GeoGeometry geometry) => geometry.GetBounds(GeoEdgeType.Geodesic)!.Value with { North = 90 };
    }

    [Fact]
    public void Bounds_Antimeridian()
    {
        var pacific = new GeoBounds(West: 170, South: -10, East: -170, North: 10);
        Assert.True(pacific.CrossesAntimeridian());
        Assert.False(new GeoBounds(0, 0, 10, 10).CrossesAntimeridian());
        Assert.True(pacific.Contains(new GeoPosition(175, 0)));
        Assert.True(pacific.Contains(new GeoPosition(-175, 0)));
        Assert.True(pacific.Contains(new GeoPosition(180, 0)));
        Assert.False(pacific.Contains(new GeoPosition(0, 0)));
        Assert.False(pacific.Contains(new GeoPosition(175, 20)));

        Assert.True(pacific.Intersects(new GeoBounds(-175, -5, -160, 5)));
        Assert.True(new GeoBounds(-175, -5, -160, 5).Intersects(pacific));
        Assert.False(pacific.Intersects(new GeoBounds(0, -5, 10, 5)));
        Assert.False(pacific.Intersects(new GeoBounds(175, 20, 176, 30)));
        Assert.True(pacific.Intersects(new GeoBounds(160, -20, -160, 20)));
        Assert.True(new GeoBounds(0, 0, 10, 10).Intersects(new GeoBounds(10, 10, 20, 20)));
        Assert.False(new GeoBounds(0, 0, 10, 10).Intersects(new GeoBounds(11, 0, 20, 10)));

        Assert.Equal(new GeoBounds(170, -20, -160, 10), pacific.Union(new GeoBounds(-175, -20, -160, 0)));
        Assert.Equal(new GeoBounds(0, -10, -170, 10), pacific.Union(new GeoBounds(0, 0, 10, 10)));
        Assert.Equal(new GeoBounds(-180, -10, 180, 10), pacific.Union(new GeoBounds(-170, -10, 170, 10)));
        Assert.Equal(new GeoBounds(160, -10, -170, 10), new GeoBounds(160, 0, 175, 5).Union(pacific));

        // Without a box that crosses the meridian, the union does not cross it either
        Assert.Equal(new GeoBounds(-180, 0, 180, 1), new GeoBounds(170, 0, 180, 1).Union(new GeoBounds(-180, 0, -170, 1)));
    }

    private static double GetSignedArea(IReadOnlyList<GeoPosition> ring)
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

    [Fact]
    public void LabelPosition_SmallPolygon()
    {
        var polygon = new GeoPolygon([[new(2.35, 48.86), new(2.35001, 48.86), new(2.35001, 48.86001), new(2.35, 48.86001), new(2.35, 48.86)]]);
        var label = polygon.LabelPosition!.Value;
        Assert.Equal(2.350005, label.Longitude, 1e-9);
        Assert.Equal(48.860005, label.Latitude, 1e-9);

        // A flat ring that is not along an axis
        label = new GeoPolygon([[new(2.1, 48.1), new(2.4, 48.4), new(2.7, 48.7)]]).LabelPosition!.Value;
        Assert.Equal(2.4, label.Longitude, 1e-9);
        Assert.Equal(48.4, label.Latitude, 1e-9);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void LabelPosition_Polygon_DoesNotDependOnTheFirstPosition()
    {
        // Edges go through the poles, and the centroid is exactly on the South Pole, a side of the bounds of the ring
        AssertSameLabel([new(12.65, 90), new(-92.35, -90), new(88.25, -90), new(-69.95, 0)]);

        // A flat ring and a ring that crosses itself: their label is the mean of their positions
        AssertSameLabel([new(0, 0), new(2, 1), new(6, 3)]);
        AssertSameLabel([new(0, 0), new(2, 2), new(2, 0), new(0, 2.0001)]);

        // Few different positions, so that the rings repeat some of them, and their parts often cancel each other
        var random = new Random(7);
        for (var i = 0; i < 2_000; i++)
        {
            AssertSameLabel([.. Enumerable.Range(0, random.Next(1, 9)).Select(_ => new GeoPosition((random.Next(8) * 45.3) - 170, (random.Next(5) * 45) - 90))]);
        }

        static void AssertSameLabel(GeoPosition[] ring)
        {
            var label = new GeoPolygon([ring]).LabelPosition;
            for (var i = 0; i < ring.Length; i++)
            {
                GeoPosition[] rotated = [.. ring[i..], .. ring[..i]];
                Assert.Equal(label, new GeoPolygon([rotated]).LabelPosition);
                Assert.Equal(label, new GeoPolygon([[.. rotated, rotated[0]]]).LabelPosition);
            }
        }
    }

    [Fact]
    public void LabelPosition_MultiPoint_DoesNotDependOnTheOrder()
    {
        GeoPosition[] positions = [new(170, 0.1), new(-170, 0.2), new(0, 0.3), new(133.3, 0.7)];
        var labels = new HashSet<GeoPosition>();
        foreach (var a in Enumerable.Range(0, 4))
        {
            foreach (var b in Enumerable.Range(0, 4).Where(i => i != a))
            {
                foreach (var c in Enumerable.Range(0, 4).Where(i => i != a && i != b))
                {
                    labels.Add(new GeoMultiPoint([positions[a], positions[b], positions[c], positions[6 - a - b - c]]).LabelPosition!.Value);
                }
            }
        }

        Assert.Single(labels);
        Assert.Equal(180, Math.Abs(new GeoMultiPoint([new(179, 0), new(-179, 0)]).LabelPosition!.Value.Longitude), 1e-9);
        Assert.Equal(new GeoPosition(0, 0), new GeoMultiPoint([new(-100, 0), new(0, 0), new(100, 0)]).LabelPosition);
        Assert.Equal(new GeoPosition(170, 5), new GeoMultiPoint([new(-190, 5)]).LabelPosition);
        Assert.Equal(new GeoMultiPoint([new(170, 0), new(-170, 0), new(0, 0)]).LabelPosition, new GeoMultiPoint([new(170, 0), new(0, 0), new(-170, 0)]).LabelPosition);
    }

    [Fact]
    public void Bounds_SameMeridian180()
    {
        var east = new GeoBounds(170, -10, 180, 10);
        var west = new GeoBounds(-180, -1, -175, 1);
        var crossing = new GeoBounds(175, -10, -175, 10);
        Assert.True(east.Contains(new GeoPosition(-180, 0)));
        Assert.True(west.Contains(new GeoPosition(180, 0)));
        Assert.False(east.Contains(new GeoPosition(-180, 11)));
        Assert.False(new GeoBounds(-10, -10, 10, 10).Contains(new GeoPosition(180, 0)));
        Assert.True(east.Intersects(west));
        Assert.True(west.Intersects(east));
        Assert.True(crossing.Contains(new GeoPosition(-180, 0)));
        Assert.True(crossing.Intersects(east));
        Assert.False(east.Intersects(new GeoBounds(-180, 11, -175, 12)));
        Assert.False(east.Intersects(new GeoBounds(-179, -1, -175, 1)));

        // Projected coordinates are not on the globe
        Assert.False(new GeoBounds(0, 0, 500_000, 500_000).Contains(new GeoPosition(-180, 0)));

        // Clip works on a map, where 180 and -180 are two sides
        var points = new GeoMultiPoint([new(180, 0), new(-180, 0), new(0, 0)]);
        Assert.Equal([new GeoPosition(180, 0), new GeoPosition(-180, 0)], Assert.IsType<GeoMultiPoint>(points.Clip(crossing)).Positions);
    }

    [Fact]
    public void Union_SmallPolygon()
    {
        var polygon = new GeoPolygon([[new(170.01, 80.01), new(170.010001, 80.01), new(170.010001, 80.010001), new(170.01, 80.010001)]]);
        var bounds = new GeoBounds(170.01, 80.01, 170.010001, 80.010001);
        var empty = new GeoPolygon([]);
        Assert.Equal(bounds, polygon.Union(empty)!.GetBounds());
        Assert.Equal(bounds, polygon.Intersection(polygon)!.GetBounds());
        Assert.Equal(bounds, new GeoPolygon([polygon.Rings[0].Reverse()]).Union(empty)!.GetBounds());
        Assert.Equal(bounds, polygon.Buffer(0.0001)!.GetBounds());
        Assert.Equal(bounds, polygon.Buffer(0) is { } buffer ? buffer.GetBounds() : null);

        // The pieces of the buffer of a small line are oriented the same way
        foreach (var direction in new[] { (1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, 1), (1, -1), (-1, -1) })
        {
            var start = new GeoPosition(170.01, 80.01);
            var end = new GeoPosition(170.01 + (direction.Item1 * 1e-6), 80.01 + (direction.Item2 * 1e-6));
            var lineBuffer = new GeoLineString([start, end]).Buffer(0.1)!;
            Assert.True(GeoPolygonContains(lineBuffer, new GeoPosition((start.Longitude + end.Longitude) / 2, (start.Latitude + end.Latitude) / 2 + 1e-8)));
        }

        static bool GeoPolygonContains(GeoGeometry geometry, GeoPosition position) => geometry.GetSimpleGeometries().Any(simple => ((GeoPolygon)simple).Contains(position));
    }

    [Fact]
    public void Clip_LineThatTouchesTheBox()
    {
        var bounds = new GeoBounds(0, 0, 1, 1);
        Assert.Equal(new GeoPosition(0, 0), Assert.IsType<GeoPoint>(new GeoLineString([new(-1, 1), new(1, -1)]).Clip(bounds)).Position);

        // An end and a middle vertex on the edge of the box
        Assert.Equal(new GeoPosition(1, 0.5), Assert.IsType<GeoPoint>(new GeoLineString([new(2, 0.3), new(1, 0.5)]).Clip(bounds)).Position);
        Assert.Equal(new GeoPosition(0, 0.3), Assert.IsType<GeoPoint>(new GeoLineString([new(-0.7, 0.1), new(0, 0.3), new(-0.7, 0.9)]).Clip(bounds)).Position);
        Assert.Equal([new GeoPosition(0, 0.3), new GeoPosition(0, 0.6)], Assert.IsType<GeoMultiPoint>(new GeoLineString([new(-1, 0), new(0, 0.3), new(-1, 0.5), new(0, 0.6), new(-1, 0.5), new(0, 0.3)]).Clip(bounds)).Positions);

        // With a part that is inside the box
        var mixed = Assert.IsType<GeoGeometryCollection>(new GeoMultiLineString([new([new(-1, 1), new(1, -1)]), new([new(0.5, 0.5), new(2, 0.5)])]).Clip(bounds));
        Assert.Equal([new GeoPosition(0.5, 0.5), new GeoPosition(1, 0.5)], Assert.Single(Assert.IsType<GeoMultiLineString>(mixed.Geometries[0]).LineStrings).Positions);
        Assert.Equal(new GeoPosition(0, 0), Assert.IsType<GeoPoint>(mixed.Geometries[1]).Position);

        // A contact next to a part of the line is not another point
        var line = Assert.IsType<GeoLineString>(new GeoLineString([new(-0.7, 0.1), new(0, 0.3), new(0.5, 0.5), new(0.5, 0.5), new(1, 0.3), new(1.7, 0.1)]).Clip(bounds));
        Assert.Equal([new GeoPosition(0, 0.3), new GeoPosition(0.5, 0.5), new GeoPosition(1, 0.3)], line.Positions);
        Assert.IsType<GeoLineString>(new GeoLineString([new(0, 0.3), new(0.5, 0.5), new(0.5, 2), new(-1, 2), new(-1, 0.3), new(0, 0.3)]).Clip(bounds));
        Assert.Null(new GeoLineString([new(-1, 0.9), new(0.9, -1)]).Clip(bounds));
    }

    [Fact]
    public void Contains_Geodesic_PoleVertex()
    {
        // A wedge, with each direction and each first vertex, and repeated poles
        GeoPosition[] wedge = [new(0, 90), new(-45, 70), new(45, 70)];
        GeoPosition[] repeatedPole = [new(45, 90), new(0, 90), new(-45, 90), new(-45, 70), new(45, 70), new(45, 90)];
        foreach (var ring in GetVariants(wedge).Concat(GetVariants(repeatedPole)))
        {
            AssertContains(ring, [new(0, 85), new(-44, 80), new(44, 89.9)], [new(0, 60), new(46, 85), new(180, 85), new(0, -85)]);
            AssertContains([.. ring.Select(position => position with { Latitude = -position.Latitude })], [new(0, -85), new(-44, -80)], [new(0, -60), new(46, -85), new(180, -85), new(0, 85)]);
            AssertContains([.. ring.Select(position => position with { Longitude = position.Longitude + 170 })], [new(170, 85), new(-146, 89)], [new(170, 60), new(0, 85)]);
        }

        // More and exactly half of the way around the pole
        foreach (var ring in GetVariants([new(0, 90), new(-120, 70), new(0, 70), new(120, 70)]))
        {
            AssertContains(ring, [new(0, 85), new(-119, 80), new(119, 80)], [new(180, 85), new(0, 60), new(121, 80), new(0, -85)]);
            AssertContains([.. ring.Select(position => position with { Latitude = -position.Latitude })], [new(0, -85), new(-119, -80)], [new(180, -85), new(0, -60), new(0, 85)]);
        }

        foreach (var ring in GetVariants([new(0, 90), new(0, 60), new(90, 60), new(180, 60)]))
        {
            AssertContains(ring, [new(90, 85), new(1, 70)], [new(-90, 85), new(90, 30), new(90, -85)]);
        }

        // From a pole to the other one, and a ring around a pole closed through it
        foreach (var ring in GetVariants([new(0, 90), new(0, 0), new(0, -90), new(90, 0)]))
        {
            AssertContains(ring, [new(45, 0), new(45, 85), new(45, -85)], [new(-45, 0), new(180, 85), new(135, 0)]);
        }

        foreach (var ring in GetVariants([new(-180, -90), new(-180, -70), new(-90, -70), new(0, -70), new(90, -70), new(180, -70), new(180, -90)]))
        {
            AssertContains(ring, [new(45, -85), new(-170, -80)], [new(45, -60), new(45, 85)]);
        }

        static IEnumerable<GeoPosition[]> GetVariants(GeoPosition[] ring)
        {
            for (var i = 0; i < ring.Length; i++)
            {
                GeoPosition[] rotated = [.. ring[i..], .. ring[..i]];
                yield return rotated;
                yield return [.. rotated.Reverse()];
                yield return [.. rotated, rotated[0]];
            }
        }

        static void AssertContains(GeoPosition[] ring, GeoPosition[] inside, GeoPosition[] outside)
        {
            var polygon = new GeoPolygon([ring]);
            Assert.DoesNotContain(inside, position => !polygon.Contains(position, GeoEdgeType.Geodesic));
            Assert.DoesNotContain(outside, position => polygon.Contains(position, GeoEdgeType.Geodesic));
        }
    }

    [Fact]
    public void GetBounds_Geodesic_Poles()
    {
        Assert.Equal(new GeoBounds(42, 90, 42, 90), new GeoPoint(new(42, 90)).GetBounds(GeoEdgeType.Geodesic));
        Assert.Equal(new GeoBounds(10, -90, 20, 90), new GeoLineString([new(10, 90), new(20, -90)]).GetBounds(GeoEdgeType.Geodesic));
        Assert.Equal(new GeoBounds(5, -90, 5, 10), new GeoMultiPoint([new(42, -90), new(5, 10)]).GetBounds(GeoEdgeType.Geodesic));
        Assert.Equal(new GeoBounds(42, 90, 42, 90), new GeoFeatureCollection { new(new GeoPoint(new(42, 90))) }.GetBounds(GeoEdgeType.Geodesic));
        Assert.Null(new GeoMultiPoint([]).GetBounds(GeoEdgeType.Geodesic));
    }

    [Fact]
    public void Distance_PartsDoNotHideTheNearestOne()
    {
        var point = new GeoPoint(new(-176.25903413130857, 62.15808061750516));
        var line = new GeoLineString([new(154.97922701061668, 63.828125593172444), new(176.78764290026746, 46.44646121954847)]);
        var other = new GeoLineString([new(-176.25903413130857, 50.142658285153104)]);
        var expected = point.Distance(line)!.Value;
        Assert.Equal(1_270_202, expected, 1.0);
        Assert.Equal(expected, point.Distance(new GeoMultiLineString([line, other])));
        Assert.Equal(expected, point.Distance(new GeoMultiLineString([other, line])));
        Assert.Equal(expected, new GeoMultiLineString([other, line]).Distance(point));
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void Distance_Collection_IsTheSmallestOfItsParts()
    {
        var random = new Random(42);
        for (var i = 0; i < 300; i++)
        {
            var point = new GeoPoint(NextPosition());
            GeoLineString[] lines = [.. Enumerable.Range(0, 5).Select(_ => new GeoLineString([NextPosition(), NextPosition()]))];
            Assert.Equal(lines.Min(line => point.Distance(line)), point.Distance(new GeoMultiLineString(lines)));
        }

        GeoPosition NextPosition() => new((random.NextDouble() * 360) - 180, (random.NextDouble() * 170) - 85);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void Distance_LongEdge_FindsTheNearestPosition()
    {
        var random = new Random(42);
        for (var i = 0; i < 300; i++)
        {
            var start = new GeoPosition((random.NextDouble() * 360) - 180, (random.NextDouble() * 170) - 85);
            var end = new GeoPosition((random.NextDouble() * 360) - 180, (random.NextDouble() * 170) - 85);
            var point = new GeoPosition((random.NextDouble() * 360) - 180, (random.NextDouble() * 170) - 85);
            var sampled = Enumerable.Range(0, 1001).Min(j => point.GetDistance(new GeoPosition(start.Longitude + ((end.Longitude - start.Longitude) * j / 1000), start.Latitude + ((end.Latitude - start.Latitude) * j / 1000))));
            var distance = new GeoPoint(point).Distance(new GeoLineString([start, end]))!.Value;

            // The samples are measured on a sphere
            Assert.True(distance <= (sampled * 1.0062) + 1, $"{start} {end} {point}: {distance} > {sampled}");
        }
    }

    [Fact]
    public void Collections_AreReadOnly()
    {
        var polygon = new GeoPolygon([[new(0, 0), new(10, 0), new(10, 10)]]);
        var line = new GeoLineString([new(0, 0), new(1, 1)]);
        object[] collections =
        [
            polygon.Rings,
            polygon.Rings[0],
            line.Positions,
            new GeoMultiPoint([new(0, 0)]).Positions,
            new GeoMultiLineString([line]).LineStrings,
            new GeoMultiPolygon([polygon]).Polygons,
            new GeoGeometryCollection([line]).Geometries,
            new GeoMultiLineString([line]).GetSimpleGeometries(),
            line.GetPositions(),
            ((GeoPolygon)polygon.Union(polygon)!).Rings[0],
        ];
        foreach (var collection in collections)
        {
            Assert.IsNotAssignableTo<Array>(collection);
            Assert.True(collection is not System.Collections.IList { IsReadOnly: false });
        }

        Assert.Equal([new GeoPosition(0, 0), new GeoPosition(1, 1)], line.Positions);
        Assert.HasCount(3, polygon.Rings[0]);
    }

    private static double GetArea(GeoGeometry geometry) => geometry.GetSimpleGeometries()
        .OfType<GeoPolygon>()
        .Sum(polygon => polygon.Rings.Count == 0 ? 0 : Math.Abs(GetSignedArea(polygon.Rings[0])) - polygon.Rings.Skip(1).Sum(ring => Math.Abs(GetSignedArea(ring))));

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void Distance_MatchesTheComparisonOfAllThePairs()
    {
        var random = new Random(42);
        for (var i = 0; i < 300; i++)
        {
            // From small geometries far from each other to large ones next to each other, on both sides of the 180th meridian
            var size = Math.Pow(10, (random.NextDouble() * 5) - 4);
            var gap = Math.Pow(10, (random.NextDouble() * 5) - 3.5);
            var (x, y) = ((random.NextDouble() * 360) - 180, (random.NextDouble() * 120) - 60);
            var first = CreateLine(random, random.Next(2, 40), x, y, size);
            var second = CreateLine(random, random.Next(2, 40), x + gap, Math.Clamp(y + (gap * (random.NextDouble() - 0.5)), -85, 85), size);
            var actual = first.Distance(second)!.Value;
            if (actual == 0)
                continue;

            var expected = Math.Min(GetDistances(first, second).Min(), GetDistances(second, first).Min());
            Assert.Equal(expected, actual, 1e-5);
            Assert.Equal(actual, second.Distance(first)!.Value, 1e-5);
            Assert.Equal(actual, new GeoMultiPoint(first.Positions).Distance(second)!.Value, Math.Max(1e-5, GetDistances(first, second).Min() - actual + 1e-5));
        }

        // Each vertex of a line and each edge of the other one, alone
        static IEnumerable<double> GetDistances(GeoLineString vertices, GeoLineString edges) =>
            from vertex in vertices.Positions
            from i in Enumerable.Range(0, edges.Positions.Count - 1)
            select new GeoPoint(vertex).Distance(new GeoLineString([edges.Positions[i], edges.Positions[i + 1]]))!.Value;

        static GeoLineString CreateLine(Random random, int count, double x, double y, double size) =>
            new(Enumerable.Range(0, count).Select(_ => new GeoPosition(x + (random.NextDouble() * size), Math.Clamp(y + (random.NextDouble() * size), -89, 89))).ToArray());
    }

    [Fact]
    public void Distance_ManyPositionsFarApart()
    {
        // Every pair is within 2% of the nearest one: comparing them all took minutes, and gigabytes of memory
        var paris = CreateTrack(5_000, 1, 2.35, 48.86);
        var london = CreateTrack(5_000, 2, -0.13, 51.51);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var distance = paris.Distance(london)!.Value;
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000_000);
        Assert.InRange(distance, 300_000, 350_000);
        Assert.Equal(paris.Positions.Where((_, i) => i % 50 == 0).Min(position => new GeoPoint(position).Distance(london)!.Value), distance, 1_000.0);
    }

    [Fact]
    public void Buffer_DenseLine()
    {
        // The distance is 100 times the length of the edges
        const double Radius = 1_000;
        var track = CreateTrack(1_000, 1, 2, 45);
        var buffer = track.Buffer(Radius)!;
        Assert.InRange(buffer.GetPositions().Count(), 100, 2_000);
        AssertBufferMatchesDistance(track, buffer, Radius, random: new Random(1));
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void Buffer_MatchesDistance()
    {
        var random = new Random(3);
        for (var i = 0; i < 20; i++)
        {
            var track = CreateTrack(random.Next(2, 200), i, (random.NextDouble() * 300) - 150, (random.NextDouble() * 120) - 60);
            var radius = Math.Pow(10, 1 + (random.NextDouble() * 2.5));
            AssertBufferMatchesDistance(track, track.Buffer(radius)!, radius, random);

            var polygon = new GeoPolygon([track.Positions]).MakeValid();
            if (!polygon.IsEmpty)
            {
                AssertBufferMatchesDistance(polygon, polygon.Buffer(radius)!, radius, random);
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    private static void AssertBufferMatchesDistance(GeoGeometry geometry, GeoGeometry buffer, double radius, Random random)
    {
        // The circles are polygons, whose sides are inside of the circle
        var tolerance = (radius * (1 - Math.Cos(Math.PI / 32))) + (radius * 0.003) + 0.1;
        var bounds = buffer.GetBounds()!.Value;
        for (var i = 0; i < 200; i++)
        {
            var position = new GeoPosition(bounds.West + (random.NextDouble() * (bounds.East - bounds.West)), bounds.South + (random.NextDouble() * (bounds.North - bounds.South)));
            var distance = geometry.Distance(new GeoPoint(position))!.Value;
            if (Math.Abs(distance - radius) > tolerance)
            {
                Assert.Equal(distance < radius, ContainsPosition(buffer, position));
            }
        }
    }

    // A track of a GPS device, with a position every 10 meters
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    private static GeoLineString CreateTrack(int count, int seed, double x, double y)
    {
        var random = new Random(seed);
        var heading = 0.0;
        var positions = new GeoPosition[count];
        for (var i = 0; i < count; i++)
        {
            positions[i] = new(x, y);
            heading += (random.NextDouble() - 0.5) * 0.3;
            x += 10 * Math.Cos(heading) / 78_000;
            y += 10 * Math.Sin(heading) / 111_000;
        }

        return new(positions);
    }

    [Fact]
    public void Buffer_CoordinatesInMeters()
    {
        // Web Mercator
        Assert.Throws<InvalidOperationException>(() => new GeoPolygon([[new(0, 0), new(261_600, 0), new(261_600, 6_250_600)]]).Buffer(100));
        Assert.Throws<InvalidOperationException>(() => new GeoPoint(new(261_600, 6_250_600)).Buffer(100));
        Assert.Throws<InvalidOperationException>(() => new GeoLineString([new(261_600, 6_250_600), new(261_700, 6_260_600)]).Buffer(100));
        Assert.Throws<InvalidOperationException>(() => new GeoGeometryCollection([new GeoPoint(new(0, 0)), new GeoMultiPoint([new(0, 90.1)])]).Buffer(100));
        Assert.Throws<InvalidOperationException>(() => new GeoPoint(new(double.NaN, 0)).Buffer(100));
        Assert.NotNull(new GeoPoint(new(200, 89)).Buffer(100));
    }

    [Fact]
    public void SplitAtAntimeridian_PolarRingWithHoles()
    {
        // A ring around the South Pole that starts at the longitude 0, with a hole from -5 to 5
        var polygon = new GeoPolygon([
            [new(0, -70), new(90, -70), new(180, -70), new(-90, -70), new(0, -70)],
            [new(-5, -80), new(5, -80), new(5, -85), new(-5, -85), new(-5, -80)]]);
        var split = Assert.IsType<GeoPolygon>(polygon.SplitAtAntimeridian());
        Assert.HasCount(2, split.Rings);
        Assert.False(split.Contains(new GeoPosition(3, -82)));
        Assert.False(split.Contains(new GeoPosition(-3, -82)));
        Assert.True(split.Contains(new GeoPosition(3, -87)));

        // A coast that follows a parallel for more than 180°: its edges are not merged into one that would cross the 180th meridian
        var coast = Assert.IsType<GeoPolygon>(new GeoPolygon([[new(-170, -70), new(-50, -70), new(70, -70), new(100, -65), new(170, -60)]]).SplitAtAntimeridian());
        Assert.False(coast.CrossesAntimeridian);
        Assert.Same(coast, coast.SplitAtAntimeridian());

        // A hole that goes around the pole too: the polygon is a band
        var band = Assert.IsType<GeoPolygon>(new GeoPolygon([
            [new(0, 60), new(120, 60), new(-120, 60)],
            [new(50, 80), new(-70, 80), new(170, 80)]]).SplitAtAntimeridian());
        Assert.Equal(new GeoBounds(-180, 60, 180, 80), band.GetBounds());
        Assert.Equal(360 * 20, GetArea(band), 1e-6);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void SplitAtAntimeridian_PolarRing_DoesNotDependOnTheFirstPosition()
    {
        var random = new Random(7);
        for (var i = 0; i < 100; i++)
        {
            var sign = i % 2 == 0 ? 1 : -1;
            var count = random.Next(4, 24);
            var coast = Enumerable.Range(0, count).Select(j => new GeoPosition(Math.Round((360.0 * (j + (random.NextDouble() * 0.9)) / count) - 180, 5, MidpointRounding.ToEven), sign * Math.Round(60 + (random.NextDouble() * 10), 5, MidpointRounding.ToEven))).ToArray();
            var (x, y) = (Math.Round((random.NextDouble() * 360) - 180, 5, MidpointRounding.ToEven), sign * 80);
            var hole = new[] { new GeoPosition(x, y), new(Wrap(x + 20), y), new(Wrap(x + 20), y + (sign * 5)), new(x, y + (sign * 5)) };
            var expected = Create(0).SplitAtAntimeridian();
            for (var start = 1; start < count; start++)
            {
                Assert.Equal(WellKnownText.Format(expected), WellKnownText.Format(Create(start).SplitAtAntimeridian()));
            }

            Assert.Equal(WellKnownText.Format(expected), WellKnownText.Format(new GeoPolygon([coast.Reverse(), hole.Reverse()]).SplitAtAntimeridian()));
            for (var j = 0; j < 50; j++)
            {
                var longitude = (random.NextDouble() * 360) - 180;
                var inHole = (longitude > x && longitude < x + 20) || longitude < x + 20 - 360;
                Assert.Equal(!inHole, ContainsPosition(expected, new GeoPosition(longitude, sign * (80 + (random.NextDouble() * 5)))));
                Assert.True(ContainsPosition(expected, new GeoPosition(longitude, sign * 75)));
                Assert.False(ContainsPosition(expected, new GeoPosition(longitude, sign * 55)));
            }

            // The polygon only reaches the pole along the 180th meridian
            Assert.All(expected.GetPositions(), position => Assert.True(Math.Abs(position.Latitude) < 90 || Math.Abs(position.Longitude) == 180));

            GeoPolygon Create(int start) => new([[.. coast[start..], .. coast[..start], coast[start]], [.. hole[(start % 4)..], .. hole[..(start % 4)]]]);
        }

        static double Wrap(double longitude) => longitude > 180 ? longitude - 360 : longitude;
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void LabelPosition_IsInTheBounds()
    {
        // The parts of the area of the ring canceled each other
        Assert.InRange(new GeoPolygon([[new(-135, -76), new(-45, -72), new(45, -84), new(135, -79)]]).LabelPosition!.Value.Latitude, -90, -72);
        Assert.InRange(new GeoPolygon([[new(0, 0), new(2, 2), new(2, 0), new(0, 2.0001), new(0, 0)]]).LabelPosition!.Value.Longitude, 0, 2);

        // A cap: the label does not depend on the first position
        var label = new GeoPolygon([[new(0, -70), new(120, -70), new(-120, -70)]]).LabelPosition!.Value;
        Assert.Equal(0, label.Longitude, 1e-9);
        Assert.Equal(-80, label.Latitude, 1e-9);
        label = new GeoPolygon([[new(-120, -70), new(0, -70), new(120, -70), new(-120, -70)]]).LabelPosition!.Value;
        Assert.Equal(0, label.Longitude, 1e-9);
        Assert.Equal(-80, label.Latitude, 1e-9);

        var random = new Random(11);
        for (var i = 0; i < 2_000; i++)
        {
            var sign = i % 2 == 0 ? 1 : -1;
            var polar = new GeoPolygon([Enumerable.Range(0, 24).Select(j => new GeoPosition((j * 15) - 180, sign * (70 + (random.NextDouble() * 10))))]);
            var position = polar.LabelPosition!.Value;
            Assert.True(polar.GetBounds(GeoEdgeType.Geodesic)!.Value.Contains(position));
            Assert.True(ContainsPosition(polar.SplitAtAntimeridian(), position));

            var crossing = new GeoPolygon([Enumerable.Range(0, random.Next(3, 9)).Select(_ => new GeoPosition(random.NextDouble() * 100, (random.NextDouble() * 180) - 90)).ToArray()]);
            Assert.True(crossing.GetBounds()!.Value.Contains(crossing.LabelPosition!.Value));

            // Any position on the globe: some of these rings cross themselves around a pole
            var any = new GeoPolygon([Enumerable.Range(0, random.Next(3, 9)).Select(_ => new GeoPosition((random.NextDouble() * 360) - 180, (random.NextDouble() * 180) - 90)).ToArray()]);
            position = any.LabelPosition!.Value;
            Assert.InRange(position.Longitude, -180, 180);
            Assert.InRange(position.Latitude, -90, 90);
        }
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void MakeValid_RingsThatTouch()
    {
        // The hole touches the exterior ring at (0, 2)
        var polygon = Assert.IsType<GeoPolygon>(new GeoPolygon([
            [new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 2), new(0, 0)],
            [new(0, 2), new(2, 3), new(2, 1), new(0, 2)]]).MakeValid());
        Assert.Equal([new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 2), new(0, 0)], polygon.Rings[0]);
        Assert.HasCount(2, polygon.Rings);
        Assert.Equal(14, GetArea(polygon), 1e-9);

        // Two holes that touch at (5, 5)
        polygon = Assert.IsType<GeoPolygon>(new GeoPolygon([
            [new(0, 0), new(10, 0), new(10, 10), new(0, 10), new(0, 0)],
            [new(2, 3), new(2, 7), new(5, 5), new(2, 3)],
            [new(5, 5), new(8, 7), new(8, 3), new(5, 5)]]).MakeValid());
        Assert.HasCount(3, polygon.Rings);
        Assert.Equal(88, GetArea(polygon), 1e-9);

        // A hole that touches the exterior ring twice cuts the polygon in two
        var cut = Assert.IsType<GeoMultiPolygon>(new GeoPolygon([
            [new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 0)],
            [new(0, 2), new(2, 3), new(4, 2), new(2, 1), new(0, 2)]]).MakeValid());
        Assert.HasCount(2, cut.Polygons);
        Assert.Equal(12, GetArea(cut), 1e-9);

        // Small coordinates, so that many rings touch
        var random = new Random(5);
        for (var i = 0; i < 500; i++)
        {
            var geometry = new GeoPolygon([CreateRing(), CreateRing(), CreateRing()]);
            var valid = geometry.MakeValid();
            foreach (var ring in valid.GetBoundaryLines())
            {
                Assert.HasCount(ring.Positions.Count - 1, ring.Positions.Distinct());
            }

            // Each position is in an odd number of rings, before and after
            for (var j = 0; j < 20; j++)
            {
                var position = new GeoPosition((random.NextDouble() * 8) - 1, (random.NextDouble() * 8) - 1);
                Assert.Equal(geometry.Contains(position), ContainsPosition(valid, position));
            }
        }

        GeoPosition[] CreateRing() => [.. Enumerable.Range(0, random.Next(3, 7)).Select(_ => new GeoPosition(random.Next(7), random.Next(7)))];
    }

    [Fact]
    public void Lines_WithoutLength()
    {
        // A line needs two positions
        Assert.Equal([new GeoPosition(1, 1), new(1, 1)], Assert.IsType<GeoLineString>(new GeoLineString([new(1, 1), new(1, 1), new(1, 1)]).MakeValid()).Positions);
        Assert.Equal([new GeoPosition(1, 1)], Assert.IsType<GeoLineString>(new GeoLineString([new(1, 1)]).MakeValid()).Positions);
        Assert.HasCount(2, Assert.IsType<GeoMultiLineString>(new GeoMultiLineString([new GeoLineString([new(1, 1), new(1, 1)])]).MakeValid()).LineStrings[0].Positions);

        // A closed line smaller than the tolerance
        var loop = new GeoLineString([new(0, 0), new(0.01, 0), new(0.01, 0.01), new(0, 0)]);
        Assert.Null(loop.Simplify(0.1));
        Assert.Null(new GeoMultiLineString([loop]).Simplify(0.1));
        Assert.HasCount(4, Assert.IsType<GeoLineString>(loop.Simplify(0.001)).Positions);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void Clip_LineIsInTheBox()
    {
        var box = new GeoBounds(0.1, 0.2, 0.7, 0.9);
        var piece = new GeoLineString([new(0.4, 0.9), new(0, 0.7)]).Clip(box)!;
        Assert.Equal(0.1, piece.GetPositions().Last().Longitude);

        var random = new Random(9);
        var neighbor = new GeoBounds(0.7, 0.2, 1.3, 0.9);
        for (var i = 0; i < 20_000; i++)
        {
            var line = new GeoLineString([new((random.NextDouble() * 1.6) - 0.2, random.NextDouble() * 1.2), new((random.NextDouble() * 1.6) - 0.2, random.NextDouble() * 1.2)]);
            var first = line.Clip(box);
            var second = line.Clip(neighbor);
            Assert.True(first is null || first.GetPositions().All(box.Contains));
            Assert.True(second is null || second.GetPositions().All(neighbor.Contains));

            // The pieces of the two boxes meet
            if (first is GeoLineString a && second is GeoLineString b)
            {
                Assert.Contains(a.Positions.Intersect(b.Positions), position => position.Longitude == 0.7);
            }
        }
    }

    private static bool ContainsPosition(GeoGeometry geometry, GeoPosition position) => geometry switch
    {
        GeoPolygon polygon => polygon.Contains(position),
        GeoMultiPolygon multiPolygon => multiPolygon.Contains(position),
        _ => throw new ArgumentException("The geometry is not a polygon.", nameof(geometry)),
    };

    [Fact]
    public void SplitAtAntimeridian_RingThatGoesTwiceAroundThePole()
    {
        // The ring crosses itself: the polygon is what is between its two turns, and the pole is in both. The positions are
        // close to each other, so that the edges on the sphere are nearly straight.
        GeoPosition[] ring = [.. Enumerable.Range(0, 48).Select(i => new GeoPosition(Math.IEEERemainder(i * 15, 360), i is >= 12 and < 36 ? 80 : 60))];
        var polygon = new GeoPolygon([ring]);
        var expected = polygon.SplitAtAntimeridian();
        for (var i = 1; i < ring.Length; i++)
        {
            Assert.Equal(WellKnownText.Format(expected), WellKnownText.Format(new GeoPolygon([[.. ring[i..], .. ring[..i]]]).SplitAtAntimeridian()));
        }

        foreach (var (longitude, latitude, isInside) in new[] { (100, 88, false), (100, 70, true), (-100, 70, true), (100, 50, false), (-100, -80, false) })
        {
            Assert.Equal(isInside, polygon.Contains(new GeoPosition(longitude, latitude), GeoEdgeType.Geodesic));
            Assert.Equal(isInside, ContainsPosition(expected, new GeoPosition(longitude, latitude)));
        }
    }

    [Fact]
    public void Operations_CanceledToken()
    {
        var token = new CancellationToken(canceled: true);
        var polygon = new GeoPolygon([[new(0, 0), new(10, 0), new(10, 10), new(0, 10), new(0, 0)]]);
        var other = new GeoPolygon([[new(5, 5), new(15, 5), new(15, 15), new(5, 15), new(5, 5)]]);
        Action[] operations =
        [
            () => polygon.MakeValid(token),
            () => polygon.Clip(new GeoBounds(5, 5, 15, 15), token),
            () => polygon.Clip(new GeoBounds(5, 5, -15, 15), token),
            () => polygon.Simplify(0.1, token),
            () => polygon.Union(other, token),
            () => polygon.Intersection(other, token),
            () => polygon.Difference(other, token),
            () => polygon.SplitAtAntimeridian(token),
            () => polygon.Distance(other, token),
            () => polygon.Buffer(100, options: null, token),
        ];
        foreach (var operation in operations)
        {
            Assert.ThrowsAny<OperationCanceledException>(operation);
        }
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void Operations_CancelWhileRunning()
    {
        #region GeoGeometry_Cancel
        // The edges of this ring cross each other tens of millions of times: repairing it would take minutes
        var random = new Random(1);
        var ring = Enumerable.Range(0, 20_000).Select(_ => new GeoPosition(random.NextDouble() * 40, random.NextDouble() * 40));
        var polygon = new GeoPolygon([ring]);

        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        Assert.Throws<OperationCanceledException>(() => polygon.MakeValid(cancellationTokenSource.Token));
        #endregion
    }

    // Comparing the edges two by two would take many minutes for the largest geometries of these tests
    [Theory]
    [InlineData(0, 10_000)]
    [InlineData(45, 70_000)]
    [InlineData(90, 10_000)]
    [InlineData(200, 10_000)]
    public void MakeValid_ManyLongEdges(double angle, int count)
    {
        var comb = CreateComb(count, angle);
        var valid = Assert.IsType<GeoPolygon>(comb.MakeValid(TestContext.Current.CancellationToken));
        Assert.Single(valid.Rings);
        Assert.InRange(valid.Rings[0].Count, 4 * count, (4 * count) + 10);
        Assert.Equal(Math.Abs(GetSignedArea(comb.Rings[0])), Math.Abs(GetSignedArea(valid.Rings[0])), 0.01);
    }

    [Fact]
    public void Simplify_LongZigzag()
    {
        // The furthest position is always near an end of the line: the whole line would be compared for each position
        const int Count = 700_000;
        var line = new GeoLineString(Enumerable.Range(0, Count).Select(i => new GeoPosition(i * 1e-4, i % 2)).ToArray());
        Assert.HasCount(Count, Assert.IsType<GeoLineString>(line.Simplify(1e-9, TestContext.Current.CancellationToken)).Positions);
        Assert.HasCount(2, Assert.IsType<GeoLineString>(line.Simplify(1, TestContext.Current.CancellationToken)).Positions);
    }

    [Fact]
    public void Distance_LongitudesOutOfRange()
    {
        var line = new GeoLineString([new(0, 0), new(1, 1)]);
        var far = new GeoLineString([new(-1e6, 40), new(1e6, 41)]);
        Assert.Throws<InvalidOperationException>(() => far.Distance(line));
        Assert.Throws<ArgumentException>(() => line.Distance(far));
        Assert.Throws<InvalidOperationException>(() => new GeoPolygon([[new(0, 0), new(1, 0), new(1e6, 1), new(0, 0)]]).Distance(line));

        // Only the edges depend on the range, and the largest longitude is in it
        Assert.Equal(new GeoPoint(new(0, 10)).Distance(line)!.Value, new GeoPoint(new(360_000, 10)).Distance(line)!.Value, 0.001);
        Assert.NotNull(line.Distance(new GeoLineString([new(-100_000, 40), new(100_000, 41)])));
    }

    [Fact]
    public void Distance_ManyLongParallelEdges()
    {
        const int Count = 5_000;
        var first = CreateLines(0);
        var second = CreateLines(5e-7);
        Assert.Equal(0.0389, first.Distance(second, TestContext.Current.CancellationToken)!.Value, 0.0001);

        static GeoMultiLineString CreateLines(double offset) => new(Enumerable.Range(0, Count).Select(i => new GeoLineString([new(offset + (i * 1e-6), 0), new(offset + 10 + (i * 1e-6), 10)])));
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void Distance_TreesOfLongEdges_SameResult()
    {
        var random = new Random(5);
        for (var i = 0; i < 300; i++)
        {
            var gap = Math.Pow(10, (random.NextDouble() * 4) - 3);
            var first = CreateGeometry(random, 0, gap);
            var second = CreateGeometry(random, 5 * gap, gap);
            var expected = first.Distance(second)!.Value;
            Assert.Equal(expected, GeoDistance.GetDistance(first, second, maxOperationsPerItem: 0, TestContext.Current.CancellationToken)!.Value, 1e-6);
        }

        // Nearly parallel edges, from much shorter to much longer than the distance between them, or points
        static GeoGeometry CreateGeometry(Random random, double x, double gap)
        {
            var count = random.Next(1, 60);
            var length = Math.Pow(10, (random.NextDouble() * 3) - 2);
            if (random.Next(4) == 0)
                return new GeoMultiPoint(Enumerable.Range(0, count).Select(i => new GeoPosition(x + (i * gap / 10), random.NextDouble())));

            return new GeoMultiLineString(Enumerable.Range(0, count).Select(i => new GeoLineString(
                [new(x + (i * gap / 10), 45), new(x + (i * gap / 10) + (random.NextDouble() * gap / 50), 45 + length)])));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(123)]
    public void SegmentPairFinder_LongParallelSegments_VisitsFewPairs(double angle)
    {
        // The bounds of most pairs overlap when the segments are not along an axis: there are 8 million pairs
        var ring = CreateComb(1_000, angle).Rings[0];
        var items = new SegmentPairFinder<CountingVisitor>.Item[ring.Count - 1];
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = new(ring[i].Longitude, ring[i].Latitude, ring[i + 1].Longitude, ring[i + 1].Latitude);
        }

        var visits = new List<(int First, int Second)>();
        Assert.True(new SegmentPairFinder<CountingVisitor>(items, 1e-7, new CountingVisitor(visits), TestContext.Current.CancellationToken).Run());

        // Each edge and the next one, in one or a few slabs
        Assert.All(Enumerable.Range(0, items.Length - 1), i => Assert.Contains((i, i + 1), visits));
        Assert.InRange(visits.Count, items.Length, 4 * items.Length);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void PolygonCombiner_SegmentsInSlabs_SameContours()
    {
        // Edges that cross, overlap and share their ends, from a few units of the grid to degrees
        var random = new Random(4);
        for (var i = 0; i < 300; i++)
        {
            var size = Math.Pow(10, random.Next(-6, 2));
            var steps = random.Next(2, 200);
            GeoPosition[] first = [.. Enumerable.Range(0, random.Next(3, 60)).Select(_ => CreatePosition())];
            GeoPosition[] second = [.. Enumerable.Range(0, random.Next(3, 60)).Select(_ => CreatePosition())];
            foreach (var mode in Enum.GetValues<PolygonCombineMode>())
            {
                var expected = PolygonCombiner.Combine([first], [second], mode, PolygonFillRule.EvenOdd, PolygonFillRule.EvenOdd, TestContext.Current.CancellationToken);
                var actual = PolygonCombiner.Combine([first], [second], mode, PolygonFillRule.EvenOdd, PolygonFillRule.EvenOdd, maxComparisonsPerSegment: 0, TestContext.Current.CancellationToken);
                Assert.Equal(expected.SelectMany(contour => contour), actual.SelectMany(contour => contour));
                Assert.Equal(expected.Select(contour => contour.Length), actual.Select(contour => contour.Length));
            }

            GeoPosition CreatePosition() => new(random.Next(steps) * size / steps, random.Next(steps) * size / steps);
        }
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Reproducible test data")]
    public void FurthestPositionFinder_MatchesTheComparisonOfAllThePositions()
    {
        var random = new Random(8);
        for (var i = 0; i < 200; i++)
        {
            // Random walks, positions on a grid, and zigzags, whose positions are as far as each other
            var kind = random.Next(3);
            var positions = new GeoPosition[random.Next(3, 600)];
            var (x, y) = (0.0, 0.0);
            for (var j = 0; j < positions.Length; j++)
            {
                (x, y) = kind switch
                {
                    0 => (x + random.NextDouble() - 0.4, y + random.NextDouble() - 0.5),
                    1 => (random.Next(10), random.Next(10)),
                    _ => (j * 0.5, j % 2),
                };
                positions[j] = new(x, y);
            }

            var finder = new FurthestPositionFinder(positions);
            for (var j = 0; j < 20; j++)
            {
                var start = random.Next(positions.Length - 1);
                var end = random.Next(start + 1, positions.Length);
                var tolerance = random.Next(3);
                var expected = -1;
                double max = tolerance;
                for (var k = start + 1; k < end; k++)
                {
                    var distance = GeoOperations.SquaredDistanceToSegment(positions[k], positions[start], positions[end]);
                    if (distance > max)
                    {
                        (expected, max) = (k, distance);
                    }
                }

                Assert.Equal(expected, finder.Find(start, end, tolerance));
            }
        }
    }

    [Fact]
    public void MakeValid_HolesInNestedPolygons()
    {
        // Squares in each other, which are exterior rings and holes in turn, next to a ring with many positions and many holes
        const int Count = 60;
        var rings = new List<IReadOnlyList<GeoPosition>>();
        for (var i = 0; i < Count; i++)
        {
            rings.Add(CreateSquare(-100 + (i * 0.1), -10 + (i * 0.1), 20 - (i * 0.2)));
        }

        rings.Add([.. Enumerable.Range(0, 200).Select(i => new GeoPosition(30 + (20 * Math.Cos(i * Math.Tau / 200)), 20 * Math.Sin(i * Math.Tau / 200)))]);
        for (var i = 0; i < 100; i++)
        {
            rings.Add(CreateSquare(20 + (i % 10), i / 10, 0.5));
        }

        var valid = Assert.IsType<GeoMultiPolygon>(new GeoPolygon(rings).MakeValid());
        Assert.HasCount((Count / 2) + 1, valid.Polygons);
        foreach (var polygon in valid.Polygons)
        {
            // The hole of a square is the next one
            var west = polygon.GetBounds()!.Value.West;
            Assert.HasCount(west < 0 ? 2 : 101, polygon.Rings);
            Assert.True(west > 0 || Math.Abs(polygon.Rings[1].Min(position => position.Longitude) - west - 0.1) < 1e-9);
        }

        static GeoPosition[] CreateSquare(double x, double y, double size) => [new(x, y), new(x + size, y), new(x + size, y + size), new(x, y + size), new(x, y)];
    }

    // A polygon with long teeth, whose edges do not cross: 4 positions for each tooth
    private static GeoPolygon CreateComb(int count, double angle)
    {
        const double Size = 40;
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        var ring = new List<GeoPosition>((count * 4) + 4);
        for (var i = 0; i < count; i++)
        {
            var x = i * Size / count;
            var width = 0.4 * Size / count;
            Add(x, 0);
            Add(x, Size);
            Add(x + width, Size);
            Add(x + width, 0);
        }

        Add(Size, 0);
        Add(Size, -1);
        Add(0, -1);
        ring.Add(ring[0]);
        return new GeoPolygon([ring]);

        void Add(double x, double y) => ring.Add(new((x * cos) - (y * sin), (x * sin) + (y * cos)));
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly struct CountingVisitor(List<(int First, int Second)> visits) : ISegmentPairVisitor
    {
        public bool Visit(int first, int second, double left, double right)
        {
            visits.Add((first, second));
            return true;
        }
    }
}
