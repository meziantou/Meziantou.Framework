---
title: TCX
description: Read the activities and courses of Training Center XML files, with their heart rate, cadence and power.
---

TCX, Training Center XML, is a format of the activities and courses of sports devices and apps. [Tcx](cref:Meziantou.Framework.Geo.Tcx) reads it. This example computes the average power of a ride:

<!-- ref:../../../tests/Meziantou.Framework.Geo.Tests/TcxTests.cs;region=Geo_TcxPower;format=md-fenced-code-block;dedent=true -->
```csharp
GeoFeatureCollection features;
using (var stream = File.OpenRead("activity.tcx"))
{
    features = Tcx.Read(stream);
}

// A value per position, null when the device recorded none
var ride = features.First(feature => (string?)feature.Properties["type"] is "Biking");
var power = ride.PositionData!.Numbers[GeoPositionData.Power];
Assert.Equal(210, power.Average());
```
<!-- endref -->

## What the reader keeps

- Each activity and course is a [GeoMultiLineString](cref:Meziantou.Framework.Geo.GeoMultiLineString), with a line per `Track`. The activities of the multi-sport sessions are included. A course point is a [GeoPoint](cref:Meziantou.Framework.Geo.GeoPoint).
- The altitude and the time of a point are the ones of its position. A time that does not start with a full date (`2024-05-01`) is ignored. The heart rate, the cadence, the distance and, from the Garmin activity extension, the speed, the power and the running cadence are columns of [PositionData](cref:Meziantou.Framework.Geo.GeoFeature.PositionData), named by the constants of [GeoPositionData](cref:Meziantou.Framework.Geo.GeoPositionData).
- The [Id](cref:Meziantou.Framework.Geo.GeoFeature.Id) of an activity is its `Id`. The properties are `name`, `type` (the sport of an activity, the type of a course point), `desc` (the notes), the `time` of a course point, and [gpxType](cref:Meziantou.Framework.Geo.Gpx.TypePropertyName), `trk` or `wpt`.

[Gpx.Write](cref:Meziantou.Framework.Geo.Gpx.Write) writes the features as they are, with their sensors.

The points without a position are skipped, as are the activities without any position. The summaries of the laps, the workouts and the other extensions are ignored.
