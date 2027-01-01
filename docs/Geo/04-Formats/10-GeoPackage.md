---
title: GeoPackage
description: Read the feature tables of GeoPackage files, the SQLite format of GDAL, QGIS and ArcGIS, whole or one row at a time, and only the features of a region.
---

[GeoPackage](https://www.geopackage.org/) is the SQLite database that GDAL, QGIS and ArcGIS use to store layers: each layer is a table of features, often with an R-tree spatial index. The reader is in the `Meziantou.Framework.Geo.GeoPackage` package, so that the main package does not depend on SQLite:

```shell
dotnet add package Meziantou.Framework.Geo.GeoPackage
```

## Read a table

[GeoPackage.GetTables](cref:Meziantou.Framework.Geo.GeoPackage.GetTables) lists the feature tables of a file, and [GeoPackage.Read](cref:Meziantou.Framework.Geo.GeoPackage.Read) reads one. The table name can be omitted when the file has a single one:

<!-- ref:../../../tests/Meziantou.Framework.Geo.GeoPackage.Tests/GeoPackageTests.cs;region=GeoGeoPackage_Read;format=md-fenced-code-block;dedent=true -->
```csharp
var cities = GeoPackage.Read("TestData/places.gpkg", "cities");
var paris = cities[0];
Assert.Equal("1", paris.Id); // The primary key of the table
Assert.Equal(2_102_650, paris.Properties["population"]); // A MEDIUMINT column is an int
Assert.Equal(new GeoPosition(2.3522, 48.8566), ((GeoPoint)paris.Geometry!).Position);

// Write the features in another format, such as GeoJSON
var geoJson = GeoJson.Format(cities);
```
<!-- endref -->

Both methods also take an open `SqliteConnection`, for a database in memory or a connection your application already has.

## Read a large table or a region

[GeoPackage.ReadFeaturesAsync](cref:Meziantou.Framework.Geo.GeoPackage.ReadFeaturesAsync) returns the features one at a time, as SQLite reads the rows: only the row being read is in memory. Set [GeoPackageReaderOptions.Bounds](cref:Meziantou.Framework.Geo.GeoPackageReaderOptions.Bounds) to read only the features whose bounds intersect a box. When the table has an R-tree spatial index, as the tables GDAL writes have, the index finds the rows to read:

<!-- ref:../../../tests/Meziantou.Framework.Geo.GeoPackage.Tests/GeoPackageTests.cs;region=GeoGeoPackage_ReadFeaturesAsync;format=md-fenced-code-block;dedent=true -->
```csharp
// The layers of a GeoPackage file are its feature tables
var tables = GeoPackage.GetTables("TestData/places.gpkg");
Assert.Contains("cities", tables);

// The rows are read one at a time; with a box, the R-tree spatial index of the table finds the rows to read
var europe = new GeoBounds(West: -10, South: 35, East: 30, North: 60);
var names = new List<string?>();
await foreach (var city in GeoPackage.ReadFeaturesAsync("TestData/places.gpkg", "cities", new GeoPackageReaderOptions { Bounds = europe }))
{
    names.Add((string?)city.Properties["name"]);
}

Assert.Contains("Paris", names);
Assert.DoesNotContain("Tokyo", names);
```
<!-- endref -->

Without an index, every row is read, but the geometries whose stored envelope is outside the box are not decoded.

The features are kept whole: a feature that crosses the edge of the box is not cut. Cut them with [Clip](cref:Meziantou.Framework.Geo.GeoGeometry.Clip), see [geometry operations](../06-GeometryOperations.md).

## What the reader keeps

- **Geometries**: the standard GeoPackage geometries, read as [WellKnownBinary](cref:Meziantou.Framework.Geo.WellKnownBinary) reads them, with their altitudes and measures. An empty or `NULL` geometry gives a feature without geometry. The extended geometries of GeoPackage extensions throw a `FormatException`.
- **Identifier**: the [Id](cref:Meziantou.Framework.Geo.GeoFeature.Id) of a feature is the text of the primary key of the table, such as `fid`.
- **Properties**: the other columns, including the generated ones, with the type their declared type gives: a `bool` for `BOOLEAN`, an `sbyte`, `short`, `int` or `long` for `TINYINT`, `SMALLINT`, `MEDIUMINT` and `INTEGER`, a `float` for `FLOAT`, a `double` for `DOUBLE` and `REAL`, a `string` for `TEXT`, a `DateOnly` for `DATE`, a `DateTimeOffset` for `DATETIME` and an array of bytes for `BLOB`. A `DATE` or a `DATETIME` that is not in ISO 8601 with a full date, such as `10:30`, is the `string` of the file. A `NULL` value is not a property.
- **Not kept**: the coordinate system of the table. The coordinates are expected to be longitudes and latitudes (EPSG:4326), and are not converted otherwise.

## Read a file from an untrusted source

The schema of a SQLite database is code: a feature table can be a view, a query that SQLite runs as it is read. A file of a few kilobytes can compute gigabytes of data, or never return. For the files it opens, the reader limits this:

- A value or a row larger than [MaxValueLength](cref:Meziantou.Framework.Geo.GeoPackageReaderOptions.MaxValueLength), 64 MB by default, throws a `FormatException`.
- The schema of the file cannot call the functions of SQLite that have side effects (`PRAGMA trusted_schema = OFF`), and the tables of the format, such as `gpkg_contents`, cannot be views or virtual tables.
- An expression of a view that is read cannot have more than 50 nested levels, and views and subqueries cannot be nested more than 50 levels deep: SQLite merges them in one expression, and cannot process one that is too deep. Such a file throws a `FormatException`. A chain of `AND`, `OR` or `||` has one level per operator.
- SQLite merges the views in one query, with a copy of the expression of a column for each of its uses: the size doubles at each view that uses a column of the previous one twice. The reader estimates this size from the text of the views, and throws a `FormatException` when a view gives more than 1,000,000 tokens of SQL (names, operators and values), before SQLite expands it. The estimate is an upper bound: it uses the name that each query uses the most. The limit applies to every row of the schema that SQLite reads as a view, whatever the letter case of its type. When the feature table is a virtual table, or a view that reads one, such as a full-text search table, it applies to all the views of the file, because the reader does not know which ones the virtual table reads; an R-tree reads no view. A query of more than 1,000,000 instructions of SQLite, such as the one of generated columns that use each other several times, also throws a `FormatException`.
- Canceling the token of [ReadFeaturesAsync](cref:Meziantou.Framework.Geo.GeoPackage.ReadFeaturesAsync) stops the query that is running.

The number of rows and the duration of a read are not limited. Set [AllowViews](cref:Meziantou.Framework.Geo.GeoPackageReaderOptions.AllowViews) to `false` to reject the feature tables that are views, and the ones that are virtual tables, such as the full-text search tables, because they can read a view. Or use `ReadFeaturesAsync` with a token that is canceled after a time, and stop after a number of features. SQLite does not check the token while it prepares a query, whose size is limited.

When you give an open `SqliteConnection`, its settings are yours: set `PRAGMA trusted_schema` and the limits of SQLite before you call the reader. The size of the views is still limited, because SQLite has no setting for it. With a token, `ReadFeaturesAsync` uses the progress handler of the connection (`sqlite3_progress_handler`), and removes the one it had.

The reader opens the file in read-only mode and needs the native SQLite library, with its R-tree module to read a region. The package brings it for `Microsoft.Data.Sqlite`, with the [SQLite](https://www.nuget.org/packages/SQLite) package.
