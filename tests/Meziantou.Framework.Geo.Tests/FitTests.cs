namespace Meziantou.Framework.Geo.Tests;

public sealed class FitTests
{
    private const uint Start = 1_000_000_000;

    private static readonly DateTimeOffset StartTime = new DateTimeOffset(1989, 12, 31, 0, 0, 0, TimeSpan.Zero).AddSeconds(Start);

    private static void AssertPosition(double longitude, double latitude, GeoPosition position)
    {
        // A semicircle is 8.4e-8 degrees
        Assert.Equal(longitude, position.Longitude, 6);
        Assert.Equal(latitude, position.Latitude, 6);
    }

    [Fact]
    public void Read_Activity()
    {
        var features = FitFile.Read(FitFileBuilder.CreateActivity());
        Assert.Null(features.Name);
        var track = Assert.Single(features);
        Assert.Equal("trk", track.Properties[Gpx.TypePropertyName]);
        Assert.Equal("running", track.Properties["type"]);

        // The pause starts a segment, and the record without a position is skipped
        var segments = Assert.IsType<GeoMultiLineString>(track.Geometry).LineStrings;
        Assert.Equal([2, 1], segments.Select(segment => segment.Positions.Count));
        AssertPosition(2.35, 48.85, segments[0].Positions[0]);
        AssertPosition(-2.37, -48.87, segments[1].Positions[0]);
        Assert.Equal([35.0, 36.0, null], track.Geometry!.GetPositions().Select(position => position.Altitude));
        Assert.Equal([StartTime, StartTime.AddSeconds(1), StartTime.AddSeconds(61)], track.Geometry.GetPositions().Select(position => position.Time));

        var data = track.PositionData!;
        Assert.Equal([120.0, null, null], data.Numbers[GeoPositionData.HeartRate]);
        Assert.Equal([80.0, 81.0, null], data.Numbers[GeoPositionData.Cadence]);
        Assert.Equal([0.0, 100.0, null], data.Numbers[GeoPositionData.Distance]);
        Assert.Equal([2.5, null, null], data.Numbers[GeoPositionData.Speed]);
        Assert.Equal([210.0, null, null], data.Numbers[GeoPositionData.Power]);
        Assert.Equal([-2.0, null, null], data.Numbers[GeoPositionData.Temperature]);
    }

    [Fact]
    public void Read_Course()
    {
        var features = FitFile.Read(FitFileBuilder.CreateCourse());
        Assert.Equal("Col d'Èze", features.Name);
        Assert.HasCount(2, features);
        Assert.Equal("Col d'Èze", features[0].Properties["name"]);
        Assert.Equal("cycling", features[0].Properties["type"]);
        var positions = features[0].Geometry!.GetPositions().ToArray();
        Assert.Equal(507, positions[0].Altitude);
        Assert.Equal(new TimeSpan?[] { TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(31), TimeSpan.FromSeconds(34) }, positions.Select(position => position.Time - StartTime));
        Assert.Equal(90.5, features[0].PositionData!.GetNumber(GeoPositionData.Cadence, 0));
        Assert.Equal(5.25, features[0].PositionData!.GetNumber(GeoPositionData.Speed, 0));

        Assert.Equal("wpt", features[1].Properties[Gpx.TypePropertyName]);
        Assert.Equal("Summit", features[1].Properties["name"]);
        Assert.Equal(StartTime.AddSeconds(30), features[1].Properties["time"]);
        AssertPosition(7.3, 43.7, Assert.IsType<GeoPoint>(features[1].Geometry).Position);
    }

    [Fact]
    public void Read_Stream()
    {
        var data = FitFileBuilder.CreateActivity();
        using var stream = new CountingStream(data, canSeek: false, maxReadLength: 7);
        Assert.Equal(Gpx.Format(FitFile.Read(data)), Gpx.Format(FitFile.Read(stream)));
        Assert.Equal(data.Length, stream.BytesRead);
        Assert.Throws<ArgumentNullException>("stream", () => FitFile.Read((Stream)null!));
    }

    [Fact]
    public void Read_ChainedFiles()
    {
        var features = FitFile.Read([.. FitFileBuilder.CreateActivity(), .. FitFileBuilder.CreateCourse()]);
        Assert.Equal(["running", "cycling", null], features.Select(feature => feature.Properties.GetValueOrDefault("type")));
    }

    [Fact]
    public void Read_Sessions()
    {
        // The sessions follow the records, in any order; the records without a time follow the previous one
        var data = new FitFileBuilder()
            .Define(0, 20, [(253, 4, FitFileBuilder.UInt32), (0, 4, FitFileBuilder.SInt32), (1, 4, FitFileBuilder.SInt32)])
            .Add(0, Start - 10, 1, 1)
            .Add(0, Start + 10, 2, 2)
            .Add(0, Start + 99, 3, 3)
            .Add(0, 0xFFFFFFFF, 4, 4)
            .Add(0, Start + 100, 5, 5)
            .Define(1, 18, [(2, 4, FitFileBuilder.UInt32), (5, 1, FitFileBuilder.Enum)])
            .Add(1, Start + 100, 2)
            .Add(1, Start + 50, 3)
            .Add(1, Start, 5)
            .Add(1, Start + 5000, 99)
            .Build();
        var features = FitFile.Read(data);
        Assert.Equal(["swimming", "transition", "cycling"], features.Select(feature => feature.Properties["type"]));
        Assert.Equal([2, 2, 1], features.Select(feature => feature.Geometry!.GetPositions().Count()));
        Assert.All(features, feature => Assert.Single(Assert.IsType<GeoMultiLineString>(feature.Geometry).LineStrings));
        Assert.All(features, feature => Assert.Null(feature.PositionData));
    }

    [Fact]
    public void Read_DeveloperFieldsAndUnknownData()
    {
        var data = new FitFileBuilder()
            .Define(0, 20, [(0, 4, FitFileBuilder.SInt32), (1, 4, FitFileBuilder.SInt32), (3, 3, FitFileBuilder.UInt16), (200, 2, 0x1F)], developerFieldSize: 3)
            .Add(0, 1, 2, 0, 0)
            .AddRaw(1, 2, 3)
            .Define(1, 0xFF00, [(0, 1, FitFileBuilder.UInt8)])
            .Add(1, 1)
            .Add(0, FitFileBuilder.Semicircles(91), 2, 0, 0)
            .AddRaw(1, 2, 3)
            .Build();
        var track = Assert.Single(FitFile.Read(data));
        Assert.Single(track.Geometry!.GetPositions());
        Assert.Equal(["gpxType"], track.Properties.Keys);
        Assert.Null(track.PositionData);
    }

    [Fact]
    public void Read_NoPosition()
    {
        Assert.Empty(FitFile.Read(new FitFileBuilder().Build()));
        var indoor = new FitFileBuilder().Define(0, 20, [(3, 1, FitFileBuilder.UInt8)]).Add(0, 120).Build();
        Assert.Empty(FitFile.Read(indoor));
    }

    [Fact]
    public void Read_BlankName()
    {
        var data = new FitFileBuilder()
            .Define(0, 32, [(2, 4, FitFileBuilder.SInt32), (3, 4, FitFileBuilder.SInt32), (6, 4, FitFileBuilder.String)])
            .Add(0, 1, 2, " ")
            .Build();
        Assert.Equal(["gpxType"], Assert.Single(FitFile.Read(data)).Properties.Keys);
    }

    [Fact]
    public void Read_OptionalHeaderCrc()
    {
        var data = FitFileBuilder.Build([]);
        data[12] = 0;
        data[13] = 0;
        Assert.Throws<FormatException>(() => FitFile.Read(data)); // The CRC of the file covers the header

        // Without a CRC in the header, only the one of the file is checked
        Assert.Empty(FitFile.Read([.. data.AsSpan(0, 14), .. GetCrc(data.AsSpan(0, 14))]));

        static byte[] GetCrc(ReadOnlySpan<byte> bytes)
        {
            var crc = Internals.FitReader.ComputeCrc(bytes);
            return [(byte)crc, (byte)(crc >> 8)];
        }
    }

    [Fact]
    public void Read_Truncated()
    {
        var data = FitFileBuilder.CreateActivity();
        for (var i = 0; i < data.Length; i++)
        {
            Assert.Throws<FormatException>(() => FitFile.Read(data.AsSpan(0, i)));
        }

        Assert.Throws<FormatException>(() => FitFile.Read([.. data, 0]));
    }

    [Fact]
    public void Read_Corrupted()
    {
        var data = FitFileBuilder.CreateActivity();
        for (var i = 0; i < data.Length; i++)
        {
            // The protocol version is only covered by the CRC
            var copy = data.ToArray();
            copy[i] ^= 0x10;
            Assert.Throws<FormatException>(() => FitFile.Read(copy));
        }
    }

    [Fact]
    public void Read_InvalidRecords()
    {
        Assert.Throws<FormatException>(() => FitFile.Read(FitFileBuilder.Build([0x00])));
        Assert.Throws<FormatException>(() => FitFile.Read(FitFileBuilder.Build([0x80])));
        Assert.Throws<FormatException>(() => FitFile.Read(FitFileBuilder.Build([0x40, 0, 0, 20])));
        Assert.Throws<FormatException>(() => FitFile.Read(FitFileBuilder.Build([0x40, 0, 0, 20, 0, 1, 0, 4])));
        Assert.Throws<FormatException>(() => FitFile.Read(FitFileBuilder.Build([0x60, 0, 0, 20, 0, 0])));
        Assert.Throws<FormatException>(() => FitFile.Read(FitFileBuilder.Build([0x40, 0, 0, 20, 0, 1, 0, 4, 0x85, 0x00, 1, 2, 3])));
    }

    [Fact]
    public void ConvertToGpx_Example()
    {
        File.WriteAllBytes("activity.fit", FitFileBuilder.CreateActivity());

        #region Geo_FitConvert
        GeoFeatureCollection features;
        using (var stream = File.OpenRead("activity.fit"))
        {
            features = FitFile.Read(stream);
        }

        // The heart rates of the positions, in the order of their lines
        var activity = features[0];
        var heartRates = activity.PositionData!.Numbers[GeoPositionData.HeartRate];
        Assert.Equal("running", activity.Properties["type"]);
        Assert.Equal(120, heartRates.Max());

        // GPX keeps the times, the altitudes and the sensors
        using (var stream = File.Create("fit-activity.gpx"))
        {
            Gpx.Write(features, stream);
        }
        #endregion

        var copy = Gpx.Parse(File.ReadAllText("fit-activity.gpx"))[0];
        Assert.Equal(activity.Geometry!.GetPositions(), copy.Geometry!.GetPositions());
        foreach (var name in new[] { GeoPositionData.HeartRate, GeoPositionData.Cadence, GeoPositionData.Speed, GeoPositionData.Power, GeoPositionData.Temperature })
        {
            Assert.Equal(activity.PositionData.Numbers[name], copy.PositionData!.Numbers[name]);
        }
    }
}
