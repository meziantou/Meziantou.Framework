---
title: FIT
description: Read the activities and courses of Garmin, Wahoo, Suunto and Coros devices, with their sensors, and convert them to GPX.
---

FIT is the binary format of the activities and courses of sports devices. [FitFile](cref:Meziantou.Framework.Geo.FitFile) reads it. This example
reads an activity, gets its heart rates and converts it to GPX:

<!-- ref:../../../tests/Meziantou.Framework.Geo.Tests/FitTests.cs;region=Geo_FitConvert;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

## What the reader keeps

- Each session of an activity is a [GeoMultiLineString](cref:Meziantou.Framework.Geo.GeoMultiLineString). A pause of the timer ends a
  line. A file without a session, such as a course, is a single feature. A record belongs to the last session that starts
  before it.
- A course point is a [GeoPoint](cref:Meziantou.Framework.Geo.GeoPoint), with its `name` and its `time`.
- The altitude and the time of a record are the ones of its position. The heart rate, the cadence, the power, the
  temperature, the speed and the distance are columns of
  [PositionData](cref:Meziantou.Framework.Geo.GeoFeature.PositionData), named by the constants of
  [GeoPositionData](cref:Meziantou.Framework.Geo.GeoPositionData).
- The `type` property is the sport, such as `running`, or its number when it is not a common one. The `name` property
  and the [Name](cref:Meziantou.Framework.Geo.GeoFeatureCollection.Name) of the collection are the name of a course. The
  [gpxType](cref:Meziantou.Framework.Geo.Gpx.TypePropertyName) property is `trk` or `wpt`.
- Several files chained in one are read one after the other.

The records without a position are skipped, so an indoor activity gives no feature. The laps, the summaries and the
developer fields are ignored. GPX has no place for the distances.

A file whose CRC does not match its content, such as a truncated file, throws a `FormatException`.
