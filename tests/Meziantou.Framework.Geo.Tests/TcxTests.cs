using System.Text;

namespace Meziantou.Framework.Geo.Tests;

public sealed class TcxTests
{
    private static string GetTestDataPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "tcx", fileName);

    private static GeoFeatureCollection ReadTestData(string fileName)
    {
        using var stream = File.OpenRead(GetTestDataPath(fileName));
        return Tcx.Read(stream);
    }

    [Fact]
    public void Read_Activity()
    {
        // The activity without any position is skipped
        var features = ReadTestData("activity.tcx");
        Assert.Equal(["Biking", "Running"], features.Select(feature => feature.Properties["type"]));
        var activity = features[0];
        Assert.Equal("2024-06-15T06:12:03.000Z", activity.Id);
        Assert.Equal("trk", activity.Properties[Gpx.TypePropertyName]);
        Assert.Equal("Morning ride", activity.Properties["desc"]);
        Assert.DoesNotContain("name", activity.Properties.Keys);

        var start = new DateTimeOffset(2024, 6, 15, 6, 12, 3, TimeSpan.Zero);
        var lines = Assert.IsType<GeoMultiLineString>(activity.Geometry).LineStrings;
        Assert.HasCount(2, lines);
        Assert.Equal([new GeoPosition(5.7245, 45.1885, 212.4) { Time = start }, new GeoPosition(5.7257, 45.1891) { Time = start.AddSeconds(5) }], lines[0].Positions);
        Assert.Equal([new GeoPosition(5.7311, 45.1925) { Time = new DateTimeOffset(2024, 6, 15, 6, 20, 41, TimeSpan.Zero) }], lines[1].Positions);

        // The values of the point without a position are skipped too
        var data = activity.PositionData!;
        Assert.Equal([92.0, null, null], data.Numbers[GeoPositionData.HeartRate]);
        Assert.Equal([71.0, 85.0, null], data.Numbers[GeoPositionData.Cadence]);
        Assert.Equal([0.0, null, null], data.Numbers[GeoPositionData.Distance]);
        Assert.Equal([5.25, null, null], data.Numbers[GeoPositionData.Speed]);
        Assert.Equal([210.0, null, null], data.Numbers[GeoPositionData.Power]);
        Assert.Null(features[1].PositionData);
    }

    [Fact]
    public void Read_Course()
    {
        var features = ReadTestData("course.tcx");
        Assert.HasCount(2, features);
        Assert.Equal("Col", features[0].Properties["name"]);
        Assert.Equal("Steep", features[0].Properties["desc"]);
        Assert.Equal([500.0, 507.0], Assert.Single(Assert.IsType<GeoMultiLineString>(features[0].Geometry).LineStrings).Positions.Select(position => position.Altitude));

        var time = new DateTimeOffset(2024, 6, 15, 6, 1, 0, TimeSpan.Zero);
        Assert.Equal(new GeoPosition(7.31, 43.71, 507) { Time = time }, Assert.IsType<GeoPoint>(features[1].Geometry).Position);
        Assert.Equal(["wpt", "Top", "Summit", "View", time], new[] { Gpx.TypePropertyName, "name", "type", "desc", "time" }.Select(name => features[1].Properties[name]));
    }

    [Fact]
    public void Read_GpxRoundTrip()
    {
        var features = ReadTestData("activity.tcx");
        var copy = Gpx.Parse(Gpx.Format(features));
        Assert.Equal(features.SelectMany(feature => feature.Geometry!.GetPositions()), copy.SelectMany(feature => feature.Geometry!.GetPositions()));
        Assert.Equal(features[0].PositionData!.Numbers[GeoPositionData.Power], copy[0].PositionData!.Numbers[GeoPositionData.Power]);
    }

    [Fact]
    public void Parse_EdgeCases()
    {
        // No namespace, invalid sensors, and elements of other namespaces
        var feature = Assert.Single(Tcx.Parse("""
            <!DOCTYPE TrainingCenterDatabase>
            <TrainingCenterDatabase><Other/><Activities><Other/><Activity><Lap><Other/><Track><Other/>
              <Trackpoint><Time/><AltitudeMeters> </AltitudeMeters><Cadence>fast</Cadence><HeartRateBpm><Value><b>1</b></Value></HeartRateBpm><Position><LatitudeDegrees>1</LatitudeDegrees><LongitudeDegrees>2</LongitudeDegrees></Position></Trackpoint>
              <Position xmlns="urn:other"/>
            </Track></Lap></Activity></Activities><Activity/></TrainingCenterDatabase>
            """));
        Assert.Equal(new GeoPosition(2, 1), Assert.Single(feature.Geometry!.GetPositions()));
        Assert.Null(feature.PositionData);
        Assert.Null(feature.Id);
        Assert.Empty(Tcx.Parse("<TrainingCenterDatabase/>"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<gpx/>")]
    [InlineData("<TrainingCenterDatabase>")]
    [InlineData("<TrainingCenterDatabase><Courses><Course><Track><Trackpoint><Position/></Trackpoint></Track></Course></Courses></TrainingCenterDatabase>")]
    [InlineData("<TrainingCenterDatabase><Courses><Course><Track><Trackpoint><Position><LatitudeDegrees>91</LatitudeDegrees><LongitudeDegrees>1</LongitudeDegrees></Position></Trackpoint></Track></Course></Courses></TrainingCenterDatabase>")]
    [InlineData("<TrainingCenterDatabase><Courses><Course><Track><Trackpoint><Position><LatitudeDegrees>1</LatitudeDegrees><LongitudeDegrees>NaN</LongitudeDegrees></Position></Trackpoint></Track></Course></Courses></TrainingCenterDatabase>")]
    [InlineData("<TrainingCenterDatabase><Courses><Course><Track><Trackpoint><Time>yesterday</Time></Trackpoint></Track></Course></Courses></TrainingCenterDatabase>")]
    [InlineData("<TrainingCenterDatabase><Courses><Course><Track><Trackpoint><AltitudeMeters>high</AltitudeMeters></Trackpoint></Track></Course></Courses></TrainingCenterDatabase>")]
    public void Parse_Invalid(string tcx)
    {
        Assert.Throws<FormatException>(() => Tcx.Parse(tcx));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(tcx));
        Assert.Throws<FormatException>(() => Tcx.Read(stream));
    }

    [Fact]
    public void Power_Example()
    {
        File.Copy(GetTestDataPath("activity.tcx"), "activity.tcx", overwrite: true);

        #region Geo_TcxPower
        GeoFeatureCollection features;
        using (var stream = File.OpenRead("activity.tcx"))
        {
            features = Tcx.Read(stream);
        }

        // A value per position, null when the device recorded none
        var ride = features.First(feature => (string?)feature.Properties["type"] is "Biking");
        var power = ride.PositionData!.Numbers[GeoPositionData.Power];
        Assert.Equal(210, power.Average());
        #endregion
    }
}
