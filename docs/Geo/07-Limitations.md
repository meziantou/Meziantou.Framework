---
title: Limitations
description: "What the library does not do: some projections and datum grids, curved edges, per-point data and other formats."
---

## Coordinates

- **Few projections, no grids.** The [coordinate reference systems](05-Projections.md#convert-between-coordinate-reference-systems)
  are those of the transverse Mercator, Lambert conformal conic and Mercator projections, such as UTM, Lambert 93 and
  Web Mercator. Other projections, such as the oblique Mercator of Switzerland, the Albers or the Lambert azimuthal
  equal-area projections of statistical maps, and the state plane systems that use them, need a
  [CoordinateReferenceSystem](cref:Meziantou.Framework.Geo.CoordinateReferenceSystem) of your own. The datums are
  shifted with Helmert transformations, not with grids, so a conversion between datums is accurate to a few meters, and
  the WKT 2 definitions are only read by their EPSG code. The writers do not write the SRID of EWKT and EWKB, and
  write a `.prj` file of WGS 84.
- **Straight edges for the geometry operations.** The [geometry operations](06-GeometryOperations.md) and
  [LabelPosition](cref:Meziantou.Framework.Geo.GeoGeometry.LabelPosition) treat the edges as straight lines on an
  equirectangular map. Only [GeoPolygon.Contains](cref:Meziantou.Framework.Geo.GeoPolygon.Contains) and
  [GetBounds](cref:Meziantou.Framework.Geo.GeoGeometry.GetBounds) offer
  [great-circle edges](03-FeaturesAndGeometries.md#great-circles), computed on a sphere, not on the ellipsoid. Split
  the shapes that cross the 180th meridian with
  [SplitAtAntimeridian](cref:Meziantou.Framework.Geo.GeoGeometry.SplitAtAntimeridian) before the operations.

## Data that the model does not keep

- **Some data of the positions.** Only GPX, FIT and TCX keep the
  [data of the positions](03-FeaturesAndGeometries.md#data-of-the-positions), such as the heart rate. The one of a
  `gx:Track` is dropped, as are the other extensions of GPX and the second link of an element.
- **No laps.** The laps, the summaries and the workouts of FIT and TCX files are not read, nor the records without a
  position: an indoor activity gives no feature. The developer fields of FIT are skipped.
- **No styles.** The styles of KML and the icons of KMZ files are not read.
- **No folders.** The folders of a KML document become a `folder` property, and are not written back.

## Formats

The library does not read MapInfo, GML or CSV files, and does not write FIT, TCX, GeoPackage and GeoParquet files. GeoParquet
geometries in the native (GeoArrow) encodings are not read: only WKB is. A CSV file whose column holds WKT can be read
with `Meziantou.Framework.Csv` and [WellKnownText](cref:Meziantou.Framework.Geo.WellKnownText).

The readers of TopoJSON, KML, KMZ, GPX, FIT, TCX, WKT and WKB load the whole document in memory. GeoJSON, GeoJSON sequences,
shapefiles, FlatGeobuf, GeoPackage and GeoParquet files can be read with bounded memory with their `ReadFeaturesAsync` method, as
explained in [formats](04-Formats/01-Overview.md).
