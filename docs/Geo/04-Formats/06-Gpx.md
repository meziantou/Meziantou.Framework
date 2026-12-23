---
title: GPX
description: Read the waypoints, routes and tracks of GPS devices and sport apps, compute the length of a track, and write GPX files.
---

[GPX](https://www.topografix.com/gpx.asp) is the XML format of GPS devices and sport apps. [Gpx](cref:Meziantou.Framework.Geo.Gpx) reads GPX 1.0 and 1.1, and writes GPX 1.1. This example reads an activity and computes the length of its track:

<!-- ref:../../../tests/Meziantou.Framework.Geo.Tests/GpxTests.cs;region=Geo_GpxTrackLength;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

## What the reader keeps

Each waypoint, route and track is a feature, in the order of the document:

| GPX | Geometry |
|---|---|
| `wpt`, a waypoint | [GeoPoint](cref:Meziantou.Framework.Geo.GeoPoint) |
| `rte`, a route | [GeoLineString](cref:Meziantou.Framework.Geo.GeoLineString) |
| `trk`, a track | [GeoMultiLineString](cref:Meziantou.Framework.Geo.GeoMultiLineString), a line per segment, even when it has one |

- The elevations (`ele`) are the altitudes. The name of the file (`metadata/name`) is the [Name](cref:Meziantou.Framework.Geo.GeoFeatureCollection.Name) of the collection.
- The property named by [Gpx.TypePropertyName](cref:Meziantou.Framework.Geo.Gpx.TypePropertyName), `gpxType`, is `wpt`, `rte` or `trk`.
- The other properties are `name`, `cmt`, `desc`, `src`, `type` and `sym` as strings, the `number` of a route or a track as a `double`, the `time` of a waypoint as a `DateTimeOffset`, and the first link as `link`, `linkText` and `linkType`. A waypoint also has its GPS quality: `magvar`, `geoidheight`, `sat`, `hdop`, `vdop`, `pdop`, `ageofdgpsdata` and `dgpsid` as a `double`, and `fix` as a string.
- The `time` of each point is the [Time](cref:Meziantou.Framework.Geo.GeoPosition.Time) of its position. Its other elements (texts, links and GPS quality) are columns of the same names in the [PositionData](cref:Meziantou.Framework.Geo.GeoFeature.PositionData) of the route or of the track.
- The other metadata of the file are in the [Properties](cref:Meziantou.Framework.Geo.GeoFeatureCollection.Properties) of the collection: `desc`, `author`, `authorEmail`, `authorLink`, `copyright`, `copyrightYear`, `copyrightLicense`, `link`, `linkText`, `linkType` and `keywords` as strings, and `time` as a `DateTimeOffset`.
- Optional data that is not valid, such as an `hdop` that is not a number, or a `time` that does not start with a full date (`2024-05-01`), is ignored. The other links and extensions are dropped.

## Sensors

The heart rate, the cadence, the temperatures, the depth, the speed, the course and the bearing of the Garmin `TrackPointExtension` (versions 1 and 2), and the power that Strava and Garmin write, are columns of [PositionData](cref:Meziantou.Framework.Geo.GeoFeature.PositionData), named by the constants of [GeoPositionData](cref:Meziantou.Framework.Geo.GeoPositionData):

<!-- ref:../../../tests/Meziantou.Framework.Geo.Tests/GpxTests.cs;region=Geo_GpxSensors;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

## Times

The times give the speed of a track:

<!-- ref:../../../tests/Meziantou.Framework.Geo.Tests/GpxTests.cs;region=Geo_GpxTrackTimes;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

## Write a GPX file

<!-- ref:../../../tests/Meziantou.Framework.Geo.Tests/GpxTests.cs;region=Geo_GpxWrite;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

- A point is a waypoint, a line is a route, and a multi-line is a track. Set `gpxType` to `trk` to write a line as a track of one segment.
- As GPX requires, the waypoints come first, then the routes, then the tracks.
- The time of a position is the `time` of its point, in UTC. A waypoint whose position has no time gets its `time` property.
- The writer writes the properties, the columns of [PositionData](cref:Meziantou.Framework.Geo.GeoFeature.PositionData) and the metadata the reader reads. The sensors are written as a `TrackPointExtension` of version 2 and a Garmin `PowerInWatts` element, a whole number. The data of a position wins over the property of the same name. The values the schemas do not allow, such as a negative heart rate, the other properties, the identifiers and the measures are dropped.
- The latitudes must be from -90 to 90 and the longitudes from -180 to 180: another position throws an `ArgumentException`. The longitude 180 is written as -180, as the schema of GPX excludes it.
- A `time` property can be a `DateTimeOffset`, a `DateTime`, a `DateOnly`, or a text that starts with a full date in ISO 8601. Another text is dropped.
- GPX has no polygons: writing a polygon, a collection or a feature without a geometry throws an `ArgumentException`, as does a text with a character that XML cannot represent. Nothing is written to the stream in this case.
- [GpxWriterOptions](cref:Meziantou.Framework.Geo.GpxWriterOptions) sets the [Creator](cref:Meziantou.Framework.Geo.GpxWriterOptions.Creator) of the file and whether it is [Indented](cref:Meziantou.Framework.Geo.GpxWriterOptions.Indented).
