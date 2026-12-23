---
title: GeoJSON sequences
description: Read and write GeoJSON text sequences (RFC 8142) and newline-delimited GeoJSON (GeoJSONL, NDJSON), a feature at a time.
---

A GeoJSON sequence has a feature per record, so it can be read and appended to a feature at a time. [GeoJsonSequence](cref:Meziantou.Framework.Geo.GeoJsonSequence) reads and writes both kinds: the text sequences of [RFC 8142](https://www.rfc-editor.org/rfc/rfc8142), where a record separator (U+001E) precedes each feature, and newline-delimited GeoJSON (`.geojsonl`, `.ndjson`), with a feature per line. This example converts a large GeoJSON file, then reads the result:

<!-- ref:../../../tests/Meziantou.Framework.Geo.Tests/GeoJsonSequenceTests.cs;region=Geo_GeoJsonSequenceConvert;format=md-fenced-code-block;dedent=true -->
```csharp
// Only the feature being converted is in memory
await using (var input = File.OpenRead("large.geojson"))
await using (var output = File.Create("large.geojsonl"))
{
    await GeoJsonSequence.WriteAsync(GeoJson.ReadFeaturesAsync(input), output, new GeoJsonSequenceWriterOptions { NewlineDelimited = true });
}

await using (var stream = File.OpenRead("large.geojsonl"))
{
    await foreach (var feature in GeoJsonSequence.ReadFeaturesAsync(stream))
    {
        Assert.NotNull(feature.Properties);
    }
}
```
<!-- endref -->

- The readers detect the kind: the sequence is an RFC 8142 one when its first character that is not white space is a record separator. The records of such a sequence can span several lines.
- A record is a feature, a geometry or a collection, whose features are returned one after the other. The [GeoJSON](02-GeoJson.md) page says what is kept of each.
- [ReadFeaturesAsync](cref:Meziantou.Framework.Geo.GeoJsonSequence.ReadFeaturesAsync) and [WriteAsync](cref:Meziantou.Framework.Geo.GeoJsonSequence.WriteAsync) keep a single record in memory.
- A record that is not valid, such as the last one of a truncated file, throws a `FormatException`. When streaming, the features before it are returned first.
- [GeoJsonSequenceWriterOptions](cref:Meziantou.Framework.Geo.GeoJsonSequenceWriterOptions) sets the kind, [NewlineDelimited](cref:Meziantou.Framework.Geo.GeoJsonSequenceWriterOptions.NewlineDelimited), whether the features have a bounding box, and whether the rings of the polygons are turned in the direction that RFC 7946 wants ([FollowRightHandRule](cref:Meziantou.Framework.Geo.GeoJsonSequenceWriterOptions.FollowRightHandRule)). The default is RFC 8142.
- The [Name](cref:Meziantou.Framework.Geo.GeoFeatureCollection.Name) of the collection is not written.
