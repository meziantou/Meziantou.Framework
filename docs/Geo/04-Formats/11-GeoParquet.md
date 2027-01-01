---
title: GeoParquet
description: Read GeoParquet files, the columnar format of geospatial data lakes, one row group at a time, and skip the row groups outside of a region.
---

[GeoParquet](https://geoparquet.org/) stores features in Apache Parquet files: a column holds the geometries as WKB, and the other columns hold the properties. GDAL, GeoPandas, DuckDB and the cloud data catalogs write it for large datasets. The reader is in the `Meziantou.Framework.Geo.GeoParquet` package, which reads Parquet files itself, with no dependency outside .NET:

```shell
dotnet add package Meziantou.Framework.Geo.GeoParquet
```

## Read a file

[GeoParquet.ReadAsync](cref:Meziantou.Framework.Geo.GeoParquet.ReadAsync) reads a file or a stream. The stream must be seekable: the metadata of a Parquet file is at its end.

<!-- ref:../../../tests/Meziantou.Framework.Geo.GeoParquet.Tests/GeoParquetTests.cs;region=GeoGeoParquet_ReadAsync;format=md-fenced-code-block;dedent=true -->
```csharp
var countries = await GeoParquet.ReadAsync("TestData/example.parquet");
var canada = countries.First(country => (string?)country.Properties["name"] is "Canada");
Assert.Equal("North America", canada.Properties["continent"]);

// Write the features in another format, such as FlatGeobuf
var flatGeobuf = FlatGeobuf.Write(countries);
```
<!-- endref -->

## Read a large file or a region

A Parquet file is split into row groups. [GeoParquet.ReadFeaturesAsync](cref:Meziantou.Framework.Geo.GeoParquet.ReadFeaturesAsync) reads the columns of one row group, returns its features, then reads the next one: the memory holds a row group, compressed as it is in the file, and the dictionary and one decompressed page of each column. Set [GeoParquetReaderOptions.Bounds](cref:Meziantou.Framework.Geo.GeoParquetReaderOptions.Bounds) to read only the features whose bounds intersect a box. When the file has a bbox covering column (GeoParquet 1.1), the reader skips the row groups whose statistics show that they are outside of the box, whether the bbox columns are `FLOAT` or `DOUBLE`. In the other row groups, it reads the geometries first, and the properties only when a geometry is in the box:

<!-- ref:../../../tests/Meziantou.Framework.Geo.GeoParquet.Tests/GeoParquetTests.cs;region=GeoGeoParquet_ReadFeaturesAsync;format=md-fenced-code-block;dedent=true -->
```csharp
// The file is read one row group at a time; with a box, the row groups outside of it are skipped when the file
// has a bbox covering column
var northAmerica = new GeoBounds(West: -130, South: 25, East: -60, North: 60);
var names = new List<string?>();
await foreach (var country in GeoParquet.ReadFeaturesAsync("TestData/example.parquet", new GeoParquetReaderOptions { Bounds = northAmerica }))
{
    names.Add((string?)country.Properties["name"]);
}

Assert.Equal(["Canada", "United States of America"], names);
```
<!-- endref -->

The box can cross the 180th meridian: its west side is then east of its east side, such as `new GeoBounds(West: 170, South: -50, East: -170, North: 0)`. The bbox of a geometry can cross it too, with its `xmin` greater than its `xmax`. The statistics of a row group can hide such a bbox when it is wider than 180 degrees, and the reader may then skip the geometry.

The bounds of a geometry depend on the `edges` of its column in the metadata of the file. Without a value, or with `planar`, the edges are straight lines in degrees. With `spherical`, they are [great-circle arcs](../03-FeaturesAndGeometries.md#great-circles): a line from (-45, 60) to (45, 60) goes up to the latitude 67.8, so the reader returns it for a box around the latitude 67, and an edge from 179 to -179 crosses the 180th meridian, not the Greenwich meridian. The arcs are computed on a sphere. A geometry that has a position out of the globe, such as projected coordinates, always has planar edges. Any other value of `edges` throws a `FormatException` when you set a box. The reader trusts the bbox covering column: when a writer stores the bbox of the planar edges in a file with spherical edges, the reader may skip geometries whose arcs are in the box.

The features are kept whole: a feature that crosses the edge of the box is not cut. Cut them with [Clip](cref:Meziantou.Framework.Geo.GeoGeometry.Clip), see [geometry operations](../06-GeometryOperations.md).

## Read a file that you do not trust

A file of a few hundred bytes can declare a billion rows without a value, or share a long value between all its rows. `ReadAsync` returns every feature, so its memory has no limit. `ReadFeaturesAsync` decodes a feature when you ask for it: read the file with it, and stop after the number of features your application accepts. The decompressed pages that the columns hold at the same time are limited to 64 times the size of the file, or 1 GB for a small file: more throws a `NotSupportedException`. The cancellation token is checked at each row. With [Bounds](cref:Meziantou.Framework.Geo.GeoParquetReaderOptions.Bounds), the rows outside of the box are read without returning a feature, so counting the features does not limit the number of rows that are read: also give a cancellation token with a timeout.

## What the reader keeps

- **Geometries**: the primary geometry column of the `geo` metadata, or the one that [GeometryColumn](cref:Meziantou.Framework.Geo.GeoParquetReaderOptions.GeometryColumn) names, read as [WellKnownBinary](cref:Meziantou.Framework.Geo.WellKnownBinary) reads it, with the altitudes and the measures. A `null` or empty geometry gives a feature without geometry. The native (GeoArrow) encodings throw a `FormatException`: only WKB is read.
- **Properties**: the top-level columns that are not geometry columns, with the .NET type of the column, such as an `int`, a `long`, a `double`, a `string`, a `DateTime` or an array of bytes. A `null` value is not a property. The columns of structures, lists and maps, such as the bbox covering column, are not read.
- **Not kept**: the identifiers, as GeoParquet has none, and the coordinate system. The coordinates are expected to be longitudes and latitudes (OGC:CRS84, the default of GeoParquet), and are not converted otherwise.

## Supported Parquet files

The reader reads the files that GDAL, GeoPandas (pyarrow), DuckDB and Spark write:

- **Compression**: none, Snappy, GZIP, Brotli, LZ4 and Zstandard, on every target framework. LZO is not supported.
- **Pages and encodings**: data pages of versions 1 and 2, dictionaries, and the PLAIN, RLE, DELTA_BINARY_PACKED, DELTA_LENGTH_BYTE_ARRAY, DELTA_BYTE_ARRAY and BYTE_STREAM_SPLIT encodings.
- **Types**: the integers, signed or not, the floating-point numbers (`Half`, `float` and `double`), the booleans, the strings, the byte arrays, the decimals (a `decimal`, or the nearest `double` beyond 28 digits), the dates (`DateOnly`), the times (`TimeOnly`), the timestamps (`DateTime`, in UTC when the column is adjusted to UTC; the nanoseconds are rounded down to 100 ns) and the UUIDs (`Guid`).
- **Not supported**: encrypted files, files that have an encrypted column to read, column chunks stored in other files and column chunks of 2 GB or more (`Array.MaxLength` bytes) throw a `NotSupportedException`. Write such files with smaller row groups.

Invalid data throws a `FormatException`. So do the files that no Parquet writer produces: metadata whose structures, lists, sets and maps are nested more than 32 levels deep, column chunks that share the same bytes, and decimals of more than 4,096 bits.
