using System.Text;
using System.Text.Json;

namespace Meziantou.Framework.Geo.Tests;

public sealed class GpxTests
{
    private static string GetTestDataPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "gpx", fileName);

    private static GeoFeatureCollection ReadTestData(string fileName)
    {
        using var stream = File.OpenRead(GetTestDataPath(fileName));
        return Gpx.Read(stream);
    }

    [Fact]
    public void Read_Gdal()
    {
        // Written by GDAL 3.10.3 from a GeoJSON file split into a layer per geometry type (a VRT), with trailing spaces trimmed:
        // ogr2ogr -f GPX -dsco GPX_USE_EXTENSIONS=YES gdal.gpx in.vrt
        var features = ReadTestData("gdal.gpx");
        Assert.Null(features.Name);
        Assert.HasCount(4, features);

        Assert.Equal(new GeoPosition(2.2945, 48.8584) { Time = new DateTimeOffset(2024, 5, 1, 10, 30, 0, TimeSpan.Zero) }, Assert.IsType<GeoPoint>(features[0].Geometry).Position);
        Assert.Equal(["gpxType", "time", "name", "desc", "sym"], features[0].Properties.Keys);
        Assert.Equal("wpt", features[0].Properties[Gpx.TypePropertyName]);
        Assert.Equal(new DateTimeOffset(2024, 5, 1, 10, 30, 0, TimeSpan.Zero), features[0].Properties["time"]);
        Assert.Equal("Eiffel Tower", features[0].Properties["name"]);
        Assert.Equal("Paris, France", features[0].Properties["desc"]);
        Assert.Equal("Flag, Blue", features[0].Properties["sym"]);
        Assert.Null(features[0].Id);
        Assert.Equal("Museum", features[1].Properties["cmt"]);

        Assert.Equal("rte", features[2].Properties[Gpx.TypePropertyName]);
        Assert.Equal("Walk", features[2].Properties["name"]);
        Assert.Equal(1.0, features[2].Properties["number"]);
        Assert.Equal([new GeoPosition(2.2945, 48.8584, 35), new(2.3376, 48.8606, 40), new(2.3499, 48.853, 36)], Assert.IsType<GeoLineString>(features[2].Geometry).Positions);

        Assert.Equal("trk", features[3].Properties[Gpx.TypePropertyName]);
        Assert.Equal("running", features[3].Properties["type"]);
        var track = Assert.IsType<GeoMultiLineString>(features[3].Geometry);
        Assert.Equal([2, 3], track.LineStrings.Select(line => line.Positions.Count));
        Assert.Equal(new GeoPosition(2.33, 48.89, 34), track.LineStrings[1].Positions[2]);
    }

    [Fact]
    public void Read_Garmin()
    {
        var features = ReadTestData("garmin.gpx");
        Assert.Equal("Morning Ride", features.Name);
        Assert.HasCount(2, features);

        var waypoint = features[0];
        Assert.Equal(new GeoPosition(5.7245, 45.1885, 212.4) { Time = new DateTimeOffset(2024, 6, 15, 6, 12, 3, TimeSpan.Zero) }, Assert.IsType<GeoPoint>(waypoint.Geometry).Position);
        Assert.Equal(["gpxType", "time", "name", "sym", "type"], waypoint.Properties.Keys);
        Assert.Equal(new DateTimeOffset(2024, 6, 15, 6, 12, 3, TimeSpan.Zero), waypoint.Properties["time"]);
        Assert.Equal("Flag, Green", waypoint.Properties["sym"]);
        Assert.Equal("user", waypoint.Properties["type"]);

        Assert.Equal(["link", "linkText", "time"], features.Properties.Keys);
        Assert.Equal("connect.garmin.com", features.Properties["link"]);
        Assert.Equal("Garmin Connect", features.Properties["linkText"]);
        Assert.Equal(new DateTimeOffset(2024, 6, 15, 6, 12, 3, TimeSpan.Zero), features.Properties["time"]);
        Assert.Null(waypoint.PositionData);

        // The extensions of the track are ignored; the ones of its points are the data of its positions
        var track = features[1];
        Assert.Equal(["gpxType", "name", "type"], track.Properties.Keys);
        Assert.Equal("cycling", track.Properties["type"]);
        Assert.Equal([92.0, 101.0, null, null, null], track.PositionData!.Numbers[GeoPositionData.HeartRate]);
        Assert.Equal([71.0, 80.0, null, null, null], track.PositionData.Numbers[GeoPositionData.Cadence]);
        Assert.Equal([18.0, 18.0, null, null, null], track.PositionData.Numbers[GeoPositionData.Temperature]);
        var segments = Assert.IsType<GeoMultiLineString>(track.Geometry).LineStrings;
        Assert.Equal([3, 2], segments.Select(segment => segment.Positions.Count));
        Assert.Equal(new GeoPosition(5.72449999954551458358764648437, 45.18850000016391277313232421875, 212.39999389648438) { Time = new DateTimeOffset(2024, 6, 15, 6, 12, 3, TimeSpan.Zero) }, segments[0].Positions[0]);
        Assert.Equal(new GeoPosition(5.7322, 45.1931, 221.8) { Time = new DateTimeOffset(2024, 6, 15, 6, 20, 46, TimeSpan.Zero) }, segments[1].Positions[1]);
    }

    [Fact]
    public void Read_Strava()
    {
        var features = ReadTestData("strava.gpx");
        Assert.Null(features.Name);
        var track = Assert.Single(features);
        Assert.Equal("Lunch Run", track.Properties["name"]);
        Assert.Equal("9", track.Properties["type"]);
        var segment = Assert.Single(Assert.IsType<GeoMultiLineString>(track.Geometry).LineStrings);
        Assert.Equal(new GeoPosition(-0.124625, 51.500729, 11.2) { Time = new DateTimeOffset(2024, 9, 1, 7, 0, 0, TimeSpan.Zero) }, segment.Positions[0]);
        Assert.HasCount(4, segment.Positions);
        Assert.Equal(TimeSpan.FromSeconds(15), segment.Positions[^1].Time - segment.Positions[0].Time);
    }

    [Fact]
    public void Read_Gpx10()
    {
        // The name is a child of the gpx element, the elements of other namespaces (topografix:color) are ignored, and the
        // encoding comes from the XML declaration
        var features = ReadTestData("gpx10.gpx");
        Assert.Equal("Boston Freedom Trail", features.Name);
        Assert.Equal(["wpt", "wpt", "rte", "trk"], features.Select(feature => feature.Properties[Gpx.TypePropertyName]));
        Assert.Equal(["gpxType", "time", "name", "cmt", "desc", "sym", "type", "link", "linkText"], features[0].Properties.Keys);
        Assert.Equal(new GeoPosition(-71.063353, 42.355001, 12.192) { Time = new DateTimeOffset(2002, 2, 10, 21, 1, 29, TimeSpan.Zero) }, Assert.IsType<GeoPoint>(features[0].Geometry).Position);
        Assert.Equal("Park", features[0].Properties["sym"]);
        Assert.Equal(["gpxType", "name", "desc", "number"], features[2].Properties.Keys);
        Assert.Equal(1.0, features[2].Properties["number"]);
        Assert.Equal([new GeoPosition(-71.063353, 42.355001, 12.192), new(-71.0622, 42.3578, 16.764), new(-71.06027, 42.35834)], Assert.IsType<GeoLineString>(features[2].Geometry).Positions);
        Assert.Equal("http://www.cityofboston.gov/parks/", features[0].Properties["link"]);
        Assert.Equal("Boston Common", features[0].Properties["linkText"]);
        Assert.Equal(["BOSTCOMMON", "PARKSTCH", "OLDCORNER"], features[2].PositionData!.Texts["name"]);
        Assert.Equal(["desc", "time"], features.Properties.Keys);
        Assert.Equal([1.3, null], features[3].PositionData!.Numbers[GeoPositionData.Speed]);
        Assert.Equal([12.5, null], features[3].PositionData!.Numbers[GeoPositionData.Course]);
        Assert.Equal(2.0, features[3].Properties["number"]);
        Assert.Equal(
            [new GeoPosition(-71.063353, 42.355001, 12.192) { Time = new DateTimeOffset(2002, 2, 27, 17, 18, 33, TimeSpan.Zero) }, new(-71.0622, 42.3578, 16.764) { Time = new DateTimeOffset(2002, 2, 27, 17, 25, 10, TimeSpan.Zero) }],
            Assert.Single(Assert.IsType<GeoMultiLineString>(features[3].Geometry).LineStrings).Positions);
    }

    [Fact]
    public void Parse_EdgeCases()
    {
        var features = Gpx.Parse("""
            <!DOCTYPE gpx>
            <gpx><!-- no namespace -->
              <wpt lat="-90" lon="180"><ele> </ele><time>2024-01-02T03:04:05</time><name><![CDATA[A & B]]></name></wpt>
              <wpt lat="1e1" lon="-0.5"/>
              <rte/>
              <trk><trkseg/><trkseg><trkpt lat="1" lon="2"><name>kept</name></trkpt></trkseg></trk>
              <unknown><wpt lat="5" lon="5"/></unknown>
            </gpx>
            """);
        Assert.HasCount(4, features);
        Assert.Equal(new GeoPosition(180, -90) { Time = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero) }, Assert.IsType<GeoPoint>(features[0].Geometry).Position);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), features[0].Properties["time"]);
        Assert.Equal("A & B", features[0].Properties["name"]);
        Assert.Equal(new GeoPosition(-0.5, 10), Assert.IsType<GeoPoint>(features[1].Geometry).Position);
        Assert.Empty(Assert.IsType<GeoLineString>(features[2].Geometry).Positions);
        Assert.Equal([0, 1], Assert.IsType<GeoMultiLineString>(features[3].Geometry).LineStrings.Select(line => line.Positions.Count));
        Assert.Equal(["gpxType"], features[3].Properties.Keys);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)), Gpx.Parse("""<gpx><wpt lat="1" lon="2"><time>2024-01-02T03:04:05+02:00</time></wpt></gpx>""")[0].Properties["time"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<gpx>")]
    [InlineData("<kml/>")]
    [InlineData("<gpx><wpt lon='1'/></gpx>")]
    [InlineData("<gpx><wpt lat='1'/></gpx>")]
    [InlineData("<gpx><wpt lat='a' lon='1'/></gpx>")]
    [InlineData("<gpx><wpt lat='90.5' lon='1'/></gpx>")]
    [InlineData("<gpx><wpt lat='1' lon='NaN'/></gpx>")]
    [InlineData("<gpx><rte><rtept lat='1' lon='-181'/></rte></gpx>")]
    [InlineData("<gpx><trk><trkseg><trkpt lat='1'/></trkseg></trk></gpx>")]
    [InlineData("<gpx><wpt lat='1' lon='2'><ele>high</ele></wpt></gpx>")]
    [InlineData("<gpx><wpt lat='1' lon='2'><time>yesterday</time></wpt></gpx>")]
    [InlineData("<gpx><rte><number>one</number></rte></gpx>")]
    [InlineData("<gpx><wpt lat='1' lon='2'><name><b>bold</b></name></wpt></gpx>")]
    [InlineData("<!DOCTYPE gpx [<!ENTITY a 'b'>]><gpx><wpt lat='1' lon='2'><name>&a;</name></wpt></gpx>")]
    public void Parse_Invalid(string gpx)
    {
        Assert.Throws<FormatException>(() => Gpx.Parse(gpx));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(gpx));
        Assert.Throws<FormatException>(() => Gpx.Read(stream));
    }

    [Fact]
    public void Format_Elements()
    {
        var waypointProperties = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "summit",
            ["sym"] = "Summit",
            ["name"] = "Mont Blanc <&>",
            ["time"] = new DateTimeOffset(2024, 7, 1, 14, 30, 0, 500, TimeSpan.FromHours(2)),
            ["population"] = 0,
            [Gpx.TypePropertyName] = "trk",
        };
        GeoFeatureCollection features =
        [
            new GeoFeature(new GeoMultiLineString([new GeoLineString([new(6, 45, 1000)]), new GeoLineString([])]), new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "Track", ["number"] = 3 }),
            new GeoFeature(new GeoLineString([new(1, 2), new(3, 4, 5.5)]), new Dictionary<string, object?>(StringComparer.Ordinal) { ["number"] = 2.0, ["desc"] = "Route", ["cmt"] = 42 }),
            new GeoFeature(new GeoPoint(new(6.8652, 45.8326, 4808.73)), waypointProperties, id: "ignored"),
            new GeoFeature(new GeoMultiPoint([new(1, 2), new(3, 4)]), new Dictionary<string, object?>(StringComparer.Ordinal) { ["time"] = "2024-01-01T00:00:00+01:00", ["src"] = null }),
            new GeoFeature(new GeoLineString([new(7, 8)]), new Dictionary<string, object?>(StringComparer.Ordinal) { [Gpx.TypePropertyName] = "trk", ["number"] = -1 }),
            new GeoFeature(new GeoMultiLineString([new GeoLineString([new(9, 10)]), new GeoLineString([new(11, 12)])]), new Dictionary<string, object?>(StringComparer.Ordinal) { [Gpx.TypePropertyName] = "rte", ["number"] = "4", ["name"] = "Split" }),
        ];
        features.Name = "Alps";

        Assert.Equal(
            """<?xml version="1.0" encoding="utf-8"?><gpx version="1.1" creator="Meziantou.Framework.Geo" xmlns="http://www.topografix.com/GPX/1/1"><metadata><name>Alps</name></metadata>"""
            + """<wpt lat="45.8326" lon="6.8652"><ele>4808.73</ele><time>2024-07-01T12:30:00.5Z</time><name>Mont Blanc &lt;&amp;&gt;</name><sym>Summit</sym><type>summit</type></wpt>"""
            + """<wpt lat="2" lon="1"><time>2023-12-31T23:00:00Z</time></wpt><wpt lat="4" lon="3"><time>2023-12-31T23:00:00Z</time></wpt>"""
            + """<rte><cmt>42</cmt><desc>Route</desc><number>2</number><rtept lat="2" lon="1" /><rtept lat="4" lon="3"><ele>5.5</ele></rtept></rte>"""
            + """<rte><name>Split</name><number>4</number><rtept lat="10" lon="9" /></rte><rte><name>Split</name><number>4</number><rtept lat="12" lon="11" /></rte>"""
            + """<trk><name>Track</name><number>3</number><trkseg><trkpt lat="45" lon="6"><ele>1000</ele></trkpt></trkseg><trkseg /></trk>"""
            + """<trk><trkseg><trkpt lat="8" lon="7" /></trkseg></trk></gpx>""",
            Gpx.Format(features));
    }

    [Fact]
    public void Format_RoundTrips()
    {
        foreach (var fileName in new[] { "gdal.gpx", "garmin.gpx", "strava.gpx", "gpx10.gpx" })
        {
            var features = ReadTestData(fileName);
            var gpx = Gpx.Format(features);
            var copy = Gpx.Parse(gpx);
            Assert.Equal(gpx, Gpx.Format(copy));
            Assert.Equal(features.Name, copy.Name);
            Assert.Equal(features.Properties.OrderBy(property => property.Key, StringComparer.Ordinal), copy.Properties.OrderBy(property => property.Key, StringComparer.Ordinal));
            Assert.Equal(features.Select(feature => feature.Geometry?.Type), copy.Select(feature => feature.Geometry?.Type));
            Assert.Equal(features.SelectMany(feature => feature.Geometry!.GetPositions()), copy.SelectMany(feature => feature.Geometry!.GetPositions()));
            for (var i = 0; i < features.Count; i++)
            {
                AssertData(features[i].PositionData, copy[i].PositionData);
                Assert.Equal(features[i].Properties.OrderBy(property => property.Key, StringComparer.Ordinal), copy[i].Properties.OrderBy(property => property.Key, StringComparer.Ordinal));
            }
        }
    }

    [Fact]
    public void Format_Options()
    {
        GeoFeatureCollection features = [new GeoFeature(new GeoPoint(new(1, 2)))];
        var gpx = Gpx.Format(features, new GpxWriterOptions { Creator = "My app", Indented = true });
        Assert.Contains("creator=\"My app\"", gpx);
        Assert.Contains("\n  <wpt", gpx);
        Assert.Throws<ArgumentNullException>("value", () => new GpxWriterOptions().Creator = null!);

        using var stream = new MemoryStream();
        Gpx.Write(features, stream);
        Assert.Equal((byte)'<', stream.ToArray()[0]);
        Assert.True(stream.CanWrite);
    }

    [Fact]
    public void Format_Unsupported()
    {
        var polygon = new GeoPolygon([[new(0, 0), new(1, 0), new(1, 1), new(0, 0)]]);
        Assert.Throws<ArgumentException>("features", () => Gpx.Format([new GeoFeature(polygon)]));
        Assert.Throws<ArgumentException>("features", () => Gpx.Format([new GeoFeature(new GeoMultiPolygon([polygon]))]));
        Assert.Throws<ArgumentException>("features", () => Gpx.Format([new GeoFeature(new GeoGeometryCollection([new GeoPoint(new(1, 2))]))]));
        Assert.Throws<ArgumentException>("features", () => Gpx.Format([new GeoFeature(geometry: null)]));
        Assert.Throws<ArgumentException>("features", () => Gpx.Format([new GeoFeature(new GeoPoint(new(double.NaN, 2)))]));

        using var stream = new MemoryStream();
        Assert.Throws<ArgumentException>("features", () => Gpx.Write([new GeoFeature(new GeoPoint(new(1, 2))), new GeoFeature(polygon)], stream));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void TrackLength_Example()
    {
        File.Copy(GetTestDataPath("strava.gpx"), "activity.gpx", overwrite: true);

        #region Geo_GpxTrackLength
        GeoFeatureCollection features;
        using (var stream = File.OpenRead("activity.gpx"))
        {
            features = Gpx.Read(stream);
        }

        // A track is a multi-line string, with one line per segment
        var track = features.Single(feature => (string?)feature.Properties[Gpx.TypePropertyName] is "trk");
        var segments = ((GeoMultiLineString)track.Geometry!).LineStrings;
        var length = segments.Sum(segment => segment.GetLength());

        Assert.Equal("Lunch Run", track.Properties["name"]);
        Assert.Equal(173, Math.Round(length, MidpointRounding.AwayFromZero));
        #endregion
    }

    [Fact]
    public void TrackTimes_Example()
    {
        File.Copy(GetTestDataPath("strava.gpx"), "run.gpx", overwrite: true);

        #region Geo_GpxTrackTimes
        GeoFeatureCollection features;
        using (var stream = File.OpenRead("run.gpx"))
        {
            features = Gpx.Read(stream);
        }

        // The time of each point of the track is the Time of its position
        var segment = ((GeoMultiLineString)features[0].Geometry!).LineStrings[0];
        var start = segment.Positions[0].Time!.Value;
        var end = segment.Positions[^1].Time!.Value;
        var speed = segment.GetLength() / (end - start).TotalSeconds; // meters per second

        Assert.Equal(new DateTimeOffset(2024, 9, 1, 7, 0, 0, TimeSpan.Zero), start);
        Assert.Equal(11.6, speed, 1);
        #endregion
    }

    [Fact]
    public void Format_Times()
    {
        var time = new DateTimeOffset(2024, 6, 15, 8, 12, 3, 500, TimeSpan.FromHours(2));
        GeoFeatureCollection features =
        [
            new GeoFeature(new GeoPoint(new GeoPosition(1, 2, 3) { Time = time, Measure = 4 }), new Dictionary<string, object?>(StringComparer.Ordinal) { ["time"] = DateTimeOffset.UnixEpoch }),
            new GeoFeature(new GeoLineString([new GeoPosition(1, 2) { Time = time }, new GeoPosition(3, 4)])),
            new GeoFeature(new GeoMultiLineString([new GeoLineString([new GeoPosition(5, 6, 7) { Time = time.AddSeconds(1) }])])),
        ];

        // The time of a position is written in UTC, after the altitude, and wins over the time property of a waypoint; the measures are not written
        var gpx = Gpx.Format(features);
        Assert.Contains("""<wpt lat="2" lon="1"><ele>3</ele><time>2024-06-15T06:12:03.5Z</time></wpt>""", gpx);
        Assert.Contains("""<rtept lat="2" lon="1"><time>2024-06-15T06:12:03.5Z</time></rtept><rtept lat="4" lon="3" />""", gpx);
        Assert.Contains("""<trkpt lat="6" lon="5"><ele>7</ele><time>2024-06-15T06:12:04.5Z</time></trkpt>""", gpx);

        var copy = Gpx.Parse(gpx);
        Assert.Equal(new GeoPosition(1, 2, 3) { Time = time }, Assert.IsType<GeoPoint>(copy[0].Geometry).Position);
        Assert.Equal(time, copy[0].Properties["time"]);
        Assert.Equal([new GeoPosition(1, 2) { Time = time }, new(3, 4)], Assert.IsType<GeoLineString>(copy[1].Geometry).Positions);
        Assert.Equal(new GeoPosition(5, 6, 7) { Time = time.AddSeconds(1) }, copy[2].Geometry!.GetPositions().Single());
    }

    [Fact]
    public void Write_Example()
    {
        #region Geo_GpxWrite
        GeoFeatureCollection features =
        [
            // A point is a waypoint, and a multi-line string is a track with one segment per line
            new GeoFeature(new GeoPoint(new GeoPosition(6.8652, 45.8326, 4808)), new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = "Mont Blanc",
                ["time"] = new DateTimeOffset(2024, 7, 1, 12, 0, 0, TimeSpan.Zero),
            }),
            new GeoFeature(new GeoMultiLineString([new GeoLineString([new(6.8693, 45.9237, 1035), new(6.8814, 45.8775, 2372)])]), new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = "Ascent",
            }),
        ];
        features.Name = "Mont Blanc";

        using (var stream = File.Create("mont-blanc.gpx"))
        {
            Gpx.Write(features, stream, new GpxWriterOptions { Creator = "My application", Indented = true });
        }
        #endregion

        var copy = Gpx.Parse(File.ReadAllText("mont-blanc.gpx"));
        Assert.Equal("Mont Blanc", copy.Name);
        Assert.Equal(["wpt", "trk"], copy.Select(feature => feature.Properties[Gpx.TypePropertyName]));
    }

    [Fact]
    public void Read_InvalidCharacterInDetectedEncoding()
    {
        // "<" in UTF-32, then a surrogate (U+DB00), which UTF-32 cannot hold: creating the XML reader fails
        Assert.Throws<FormatException>(() => Gpx.Read(new MemoryStream([0x3C, 0, 0, 0, 0, 0xDB, 0, 0])));
    }

    [Fact]
    public void Read_NonAsciiBytesInDeclaration()
    {
        // A byte above 0x7F is not valid in an XML declaration; when switching to the declared encoding, .NET 10 counts each
        // one as several bytes, past the bytes read so far
        var document = "<?xml version=\"1.0"u8.ToArray().Concat(Enumerable.Repeat((byte)0xFF, 141)).Concat("\" encoding=\"UTF-8\"?>\n<a>"u8.ToArray()).Concat(Enumerable.Repeat((byte)'a', 80)).ToArray();
        Assert.Throws<FormatException>(() => Gpx.Read(new MemoryStream(document)));
    }

    private static void AssertData(GeoPositionData? expected, GeoPositionData? actual)
    {
        Assert.Equal(expected?.Numbers.Keys.Order(StringComparer.Ordinal), actual?.Numbers.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(expected?.Texts.Keys.Order(StringComparer.Ordinal), actual?.Texts.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, values) in expected?.Numbers ?? new Dictionary<string, IReadOnlyList<double?>>(StringComparer.Ordinal))
        {
            Assert.Equal(values, actual!.Numbers[name]);
        }

        foreach (var (name, values) in expected?.Texts ?? new Dictionary<string, IReadOnlyList<string?>>(StringComparer.Ordinal))
        {
            Assert.Equal(values, actual!.Texts[name]);
        }
    }

    [Fact]
    public void RoundTrip_EveryElement()
    {
        // Every element the reader keeps, in the order of the schemas, as the writer writes it
        const string PointData = "<magvar>1.5</magvar><geoidheight>-2.5</geoidheight><name>N</name><cmt>C</cmt><desc>D</desc><src>S</src><link href=\"L\"><text>T</text><type>t</type></link><sym>Y</sym><type>P</type><fix>3d</fix><sat>8</sat><hdop>1</hdop><vdop>2</vdop><pdop>3</pdop><ageofdgpsdata>4</ageofdgpsdata><dgpsid>5</dgpsid>"
            + "<extensions><gpxpx:PowerInWatts>250</gpxpx:PowerInWatts><gpxtpx:TrackPointExtension><gpxtpx:atemp>-1.5</gpxtpx:atemp><gpxtpx:wtemp>12</gpxtpx:wtemp><gpxtpx:depth>3</gpxtpx:depth><gpxtpx:hr>120</gpxtpx:hr><gpxtpx:cad>80</gpxtpx:cad><gpxtpx:speed>2.5</gpxtpx:speed><gpxtpx:course>90</gpxtpx:course><gpxtpx:bearing>360</gpxtpx:bearing></gpxtpx:TrackPointExtension></extensions>";
        const string Document = "<?xml version=\"1.0\" encoding=\"utf-8\"?><gpx version=\"1.1\" creator=\"Meziantou.Framework.Geo\" xmlns:gpxtpx=\"http://www.garmin.com/xmlschemas/TrackPointExtension/v2\" xmlns:gpxpx=\"http://www.garmin.com/xmlschemas/PowerExtension/v1\" xmlns=\"http://www.topografix.com/GPX/1/1\">"
            + "<metadata><name>N</name><desc>D</desc><author><name>A</name><email id=\"a.b\" domain=\"example.com\" /><link href=\"AL\" /></author><copyright author=\"C\"><year>2024</year><license>CL</license></copyright><link href=\"L\"><text>T</text><type>t</type></link><time>2024-01-02T03:04:05Z</time><keywords>a, b</keywords></metadata>"
            + "<wpt lat=\"1\" lon=\"2\">" + PointData + "</wpt>"
            + "<rte><link href=\"R\" /><number>1</number><rtept lat=\"1\" lon=\"2\">" + PointData + "</rtept><rtept lat=\"3\" lon=\"4\" /></rte>"
            + "<trk><link href=\"K\"><text>T</text></link><trkseg><trkpt lat=\"1\" lon=\"2\" /></trkseg><trkseg /><trkseg><trkpt lat=\"3\" lon=\"4\"><ele>5</ele><time>2024-01-02T03:04:05Z</time>" + PointData + "</trkpt></trkseg></trk></gpx>";

        var features = Gpx.Parse(Document);
        Assert.Equal(Document, Gpx.Format(features));
        Assert.Equal("a.b@example.com", features.Properties["authorEmail"]);

        // The values of a waypoint are its properties, except the sensors
        Assert.Equal(1.5, features[0].Properties["magvar"]);
        Assert.Equal("3d", features[0].Properties["fix"]);
        Assert.Equal(120, features[0].PositionData!.GetNumber(GeoPositionData.HeartRate, 0));
        Assert.Empty(features[0].PositionData!.Texts);
        Assert.Equal([1.0, null], features[1].PositionData!.Numbers["hdop"]);
        Assert.Equal([null, "L"], features[2].PositionData!.Texts["link"]);
    }

    [Fact]
    public void Parse_Extensions()
    {
        // The elements are found by their namespace, whatever the prefix
        var features = Gpx.Parse("""
            <gpx xmlns="http://www.topografix.com/GPX/1/1" xmlns:a="http://www.garmin.com/xmlschemas/TrackPointExtension/v1" xmlns:b="http://www.garmin.com/xmlschemas/TrackPointExtension/v2" xmlns:c="http://www.garmin.com/xmlschemas/PowerExtension/v1" xmlns:gpxtpx="urn:other">
            <trk><trkseg>
            <trkpt lat="1" lon="1"><extensions><a:TrackPointExtension><a:hr>1</a:hr><b:cad>1</b:cad></a:TrackPointExtension><power>2</power></extensions></trkpt>
            <trkpt lat="1" lon="1"><extensions><b:TrackPointExtension><b:hr>3</b:hr></b:TrackPointExtension><c:PowerInWatts>4</c:PowerInWatts></extensions></trkpt>
            <trkpt lat="1" lon="1"><extensions><gpxtpx:TrackPointExtension><gpxtpx:hr>5</gpxtpx:hr></gpxtpx:TrackPointExtension><gpxtpx:power>6</gpxtpx:power></extensions></trkpt>
            </trkseg></trk></gpx>
            """);
        var data = Assert.Single(features).PositionData!;
        Assert.Equal([1.0, 3.0, null], data.Numbers[GeoPositionData.HeartRate]);
        Assert.Equal([2.0, 4.0, null], data.Numbers[GeoPositionData.Power]);
        Assert.HasCount(2, data.Numbers);
    }

    [Fact]
    public void Parse_InvalidOptionalData()
    {
        // The data that older versions ignored cannot make a document invalid
        var features = Gpx.Parse("""
            <gpx xmlns:a="http://www.garmin.com/xmlschemas/TrackPointExtension/v1">
            <desc><b/></desc><time>yesterday</time><urlname>no url</urlname><email>nobody</email><author><email/><link/></author><copyright/><link/>
            <trk><link><text>no reference</text></link><trkseg><trkpt lat="1" lon="1"><hdop>bad</hdop><sat>NaN</sat><name><b>bold</b></name><link/><speed/><extensions><a:TrackPointExtension><a:hr>-</a:hr><a:cad><b/></a:cad></a:TrackPointExtension><power>x</power></extensions></trkpt></trkseg></trk></gpx>
            """);
        Assert.Equal(["gpxType"], Assert.Single(features).Properties.Keys);
        Assert.Null(features[0].PositionData);
        Assert.Equal(["authorEmail"], features.Properties.Keys);
    }

    [Fact]
    public void Format_BlankText()
    {
        // Fuzz regression: a text of white space only is read back as an empty one
        var gpx = Gpx.Format(Gpx.Parse("<gpx><wpt lat='1' lon='2'><name><![CDATA[ ]]></name></wpt></gpx>"));
        Assert.Contains("<name />", gpx);
        Assert.Equal(gpx, Gpx.Format(Gpx.Parse(gpx)));
    }

    [Fact]
    public void Parse_Gpx10Metadata()
    {
        var features = Gpx.Parse("<gpx><author>Someone</author><email>a@b.c</email><urlname>Site</urlname><url>http://example.com</url><keywords>a</keywords></gpx>");
        Assert.Equal("Someone", features.Properties["author"]);
        Assert.Equal("a@b.c", features.Properties["authorEmail"]);
        Assert.Equal("Site", features.Properties["linkText"]);
        Assert.Equal("http://example.com", features.Properties["link"]);
        Assert.Contains("""<author><name>Someone</name><email id="a" domain="b.c" /></author>""", Gpx.Format(features));
    }

    [Fact]
    public void Format_PositionData()
    {
        // The data follows the positions of the multi-geometries that are split, and wins over the properties
        GeoPositionData data = new([new(GeoPositionData.HeartRate, [100, 101.5, null])], [new("name", ["A", null, "C"])]);
        var line = new GeoMultiLineString([new GeoLineString([new(1, 1)]), new GeoLineString([new(2, 2), new(3, 3)])]);
        GeoFeatureCollection features =
        [
            new GeoFeature(line, new Dictionary<string, object?>(StringComparer.Ordinal) { [Gpx.TypePropertyName] = "rte" }) { PositionData = data },
            new GeoFeature(new GeoMultiPoint([new(1, 1), new(2, 2), new(3, 3)]), new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "P" }) { PositionData = data },
        ];
        var copy = Gpx.Parse(Gpx.Format(features));
        Assert.Equal(["A", "P", "C"], copy.Take(3).Select(feature => feature.Properties["name"]));
        Assert.Equal([100.0, 102.0, null], copy.Take(3).Select(feature => feature.PositionData?.GetNumber(GeoPositionData.HeartRate, 0)));
        Assert.Equal(["A"], copy[3].PositionData!.Texts["name"]);
        Assert.Equal([102.0, null], copy[4].PositionData!.Numbers[GeoPositionData.HeartRate]);
        Assert.Equal([null, "C"], copy[4].PositionData!.Texts["name"]);
    }

    [Theory]
    [InlineData(GeoPositionData.HeartRate, 0)]
    [InlineData(GeoPositionData.HeartRate, 256)]
    [InlineData(GeoPositionData.Cadence, -1)]
    [InlineData(GeoPositionData.Course, 361)]
    [InlineData(GeoPositionData.Power, -1)]
    [InlineData(GeoPositionData.Speed, double.NaN)]
    [InlineData("sat", 1.5)]
    [InlineData("dgpsid", 1024)]
    [InlineData("magvar", 360)]
    [InlineData("hdop", double.PositiveInfinity)]
    [InlineData("other", 1)]
    public void Format_ValuesOutsideTheSchema(string name, double value)
    {
        var line = new GeoLineString([new(1, 2)]);
        Assert.Equal(Gpx.Format([new GeoFeature(line)]), Gpx.Format([new GeoFeature(line) { PositionData = new([new(name, [value])]) }]));
    }

    [Fact]
    public void PositionData_Validation()
    {
        Assert.Throws<ArgumentException>("numbers", () => new GeoPositionData(numbers: null));
        Assert.Throws<ArgumentException>("numbers", () => new GeoPositionData([new("a", [1]), new("b", [1, 2])]));
        Assert.Throws<ArgumentException>("texts", () => new GeoPositionData([new("a", [1])], [new("a", ["x"])]));
        Assert.Throws<ArgumentException>("texts", () => new GeoPositionData([new("a", [1])], [new("b", ["x", "y"])]));
        GeoPositionData data = new([new("a", [1, null])]);
        Assert.Equal(2, data.Count);
        Assert.Null(data.GetNumber("a", 1));
        Assert.Null(data.GetNumber("b", 1));
        Assert.Null(data.GetText("a", 1));
        Assert.Throws<ArgumentOutOfRangeException>("index", () => data.GetNumber("a", 2));
        Assert.Throws<ArgumentOutOfRangeException>("index", () => data.GetText("a", -1));
        Assert.Throws<ArgumentException>("value", () => new GeoFeature(new GeoPoint(new(1, 2))) { PositionData = data });
        Assert.Throws<ArgumentException>("value", () => new GeoFeature(geometry: null) { PositionData = data });
        Assert.Same(data, new GeoFeature(new GeoLineString([new(1, 2), new(3, 4)])) { PositionData = data }.PositionData);
    }

    [Fact]
    public void Sensors_Example()
    {
        File.Copy(GetTestDataPath("garmin.gpx"), "ride.gpx", overwrite: true);

        #region Geo_GpxSensors
        GeoFeatureCollection features;
        using (var stream = File.OpenRead("ride.gpx"))
        {
            features = Gpx.Read(stream);
        }

        // A value per position of the track, in the order of its segments, null when the device recorded none
        var track = features.Single(feature => (string?)feature.Properties[Gpx.TypePropertyName] is "trk");
        var heartRates = track.PositionData!.Numbers[GeoPositionData.HeartRate];

        Assert.Equal(track.Geometry!.GetPositions().Count(), heartRates.Count);
        Assert.Equal(96.5, heartRates.Average());
        #endregion
    }

    [Fact]
    public void PositionData_Example()
    {
        #region Geo_PositionData
        // A column per kind of data, with a value or null per position
        var ride = new GeoFeature(new GeoLineString([new(5.72, 45.18), new(5.73, 45.19)]))
        {
            PositionData = new GeoPositionData(
            [
                new(GeoPositionData.HeartRate, [92, 101]),
                new(GeoPositionData.Power, [210, null]),
            ]),
        };

        Assert.Equal(101, ride.PositionData.GetNumber(GeoPositionData.HeartRate, index: 1));
        Assert.Null(ride.PositionData.GetNumber(GeoPositionData.Power, index: 1));
        #endregion
    }

    [Theory]
    [InlineData(1e-7, "0.0000001")]
    [InlineData(-1.5e-7, "-0.00000015")]
    [InlineData(1.25e-300, null)]
    [InlineData(1e16, "10000000000000000")]
    [InlineData(1.25e+25, "12500000000000000000000000")]
    [InlineData(-1.7976931348623157E+308, null)]
    [InlineData(5E-324, null)]
    [InlineData(1.5, "1.5")]
    public void Format_DecimalsHaveNoExponent(double value, string? expected)
    {
        var feature = new GeoFeature(new GeoPoint(new GeoPosition(0, 0, value)), new Dictionary<string, object?> { ["hdop"] = value });
        var text = Gpx.Format([feature]);
        var elevation = text.Split("<ele>")[1].Split("</ele>")[0];
        Assert.DoesNotContain("E", elevation, StringComparison.Ordinal);
        Assert.Contains($"<hdop>{elevation}</hdop>", text, StringComparison.Ordinal);
        Assert.Equal(value, double.Parse(elevation, System.Globalization.CultureInfo.InvariantCulture));
        if (expected is not null)
        {
            Assert.Equal(expected, elevation);
        }

        Assert.Contains("lat=\"0.0000001\" lon=\"-0.0000001\"", Gpx.Format([new GeoFeature(new GeoPoint(new GeoPosition(-1e-7, 1e-7)))]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 91)]
    [InlineData(0, -90.1)]
    [InlineData(180.1, 0)]
    [InlineData(-181, 0)]
    public void Format_PositionOutOfRange(double longitude, double latitude)
    {
        var position = new GeoPosition(longitude, latitude);
        using var stream = new MemoryStream();
        foreach (var geometry in new GeoGeometry[] { new GeoPoint(position), new GeoMultiPoint([position]), new GeoLineString([new(0, 0), position]), new GeoMultiLineString([new([new(0, 0), position])]) })
        {
            Assert.Throws<ArgumentException>(() => Gpx.Write([new GeoFeature(geometry)], stream));
        }

        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void Format_Longitude180()
    {
        // The longitudes of the schema are less than 180
        var text = Gpx.Format([new GeoFeature(new GeoPoint(new GeoPosition(180, 90)))]);
        Assert.Contains("lat=\"90\" lon=\"-180\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_Power()
    {
        var features = new GeoFeatureCollection();
        foreach (var value in new[] { 200.4, 65535, 65536, -1, double.NaN })
        {
            features.Add(new GeoFeature(new GeoPoint(new GeoPosition(0, 0))) { PositionData = new GeoPositionData([new(GeoPositionData.Power, [value])]) });
        }

        var text = Gpx.Format(features);
        var document = System.Xml.Linq.XDocument.Parse(text);
        var extensions = document.Descendants().Where(element => element.Name.LocalName is "extensions").SelectMany(element => element.Elements()).ToList();
        Assert.Equal(["200", "65535"], extensions.Select(element => element.Value));
        Assert.All(extensions, element => Assert.Equal("http://www.garmin.com/xmlschemas/PowerExtension/v1", element.Name.NamespaceName));
        Assert.Equal(200, Gpx.Parse(text)[0].PositionData!.GetNumber(GeoPositionData.Power, 0));
    }

    [Theory]
    [InlineData("12.5")]
    [InlineData("10:30")]
    [InlineData("12:30")]
    [InlineData("01/02/2024")]
    [InlineData("2024-05")]
    [InlineData("May 2024")]
    public void Time_WithoutFullDate(string text)
    {
        Assert.Throws<FormatException>(() => Gpx.Parse($"<gpx><wpt lat='1' lon='2'><time>{text}</time></wpt></gpx>"));
        Assert.Throws<FormatException>(() => Tcx.Parse($"<TrainingCenterDatabase><Activities><Activity><Lap><Track><Trackpoint><Time>{text}</Time><Position><LatitudeDegrees>1</LatitudeDegrees><LongitudeDegrees>2</LongitudeDegrees></Position></Trackpoint></Track></Lap></Activity></Activities></TrainingCenterDatabase>"));
        Assert.DoesNotContain("<time>", FormatTime(text), StringComparison.Ordinal);
    }

    [Fact]
    public void Format_Time()
    {
        Assert.DoesNotContain("<time>", FormatTime(12.5), StringComparison.Ordinal);
        Assert.DoesNotContain("<time>", FormatTime(20240501), StringComparison.Ordinal);
        Assert.DoesNotContain("<time>", FormatTime(JsonDocument.Parse("12.5").RootElement), StringComparison.Ordinal);
        Assert.Contains("<time>2024-05-01T07:30:00Z</time>", FormatTime(JsonDocument.Parse("\"2024-05-01T09:30:00+02:00\"").RootElement), StringComparison.Ordinal);
        Assert.Contains("<time>2024-05-01T07:30:00Z</time>", FormatTime(" 2024-05-01 07:30 "), StringComparison.Ordinal);
        Assert.Contains("<time>2024-05-01T00:00:00Z</time>", FormatTime("2024-05-01"), StringComparison.Ordinal);
        Assert.Contains("<time>2024-05-01T00:00:00Z</time>", FormatTime(new DateOnly(2024, 5, 1)), StringComparison.Ordinal);
    }

    private static string FormatTime(object value) => Gpx.Format([new GeoFeature(new GeoPoint(new(1, 2)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["time"] = value })]);

    [Fact]
    public void Write_InvalidCharacter()
    {
        using var stream = new MemoryStream();
        foreach (var name in new[] { "a\u0001", "a\uFFFF", "a\uD83D", "\uDE00a" })
        {
            GeoFeatureCollection features = [new GeoFeature(new GeoPoint(new(1, 2))), new GeoFeature(new GeoPoint(new(1, 2)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = name })];
            Assert.Throws<ArgumentException>(() => Gpx.Write(features, stream));
            Assert.Throws<ArgumentException>(() => Gpx.Write(new GeoFeatureCollection { Name = name }, stream));

            var data = new GeoPositionData(numbers: null, [new("name", [name])]);
            Assert.Throws<ArgumentException>(() => Gpx.Write([new GeoFeature(new GeoPoint(new(1, 2))) { PositionData = data }], stream));
        }

        Assert.Equal(0, stream.Length);

        // The other properties are not written, so their text does not matter
        Gpx.Write([new GeoFeature(new GeoPoint(new(1, 2)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "\U0001F600", ["other"] = "a\u0001" })], stream);
        Assert.Equal("\U0001F600", Gpx.Parse(Encoding.UTF8.GetString(stream.ToArray()))[0].Properties["name"]);
    }
}
