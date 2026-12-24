---
title: Introduction
description: What map bundles are, the layers they hold, and where their data comes from.
---

`Meziantou.Framework.Geo.Maps` loads map bundles: the map of a region, the world, a continent or a country, embedded in an assembly of the application or stored next to it, so that an application draws maps without a map server or a network connection.

## What a bundle holds

A bundle is the map of a region in its layers:

| Layer | Geometries | Properties |
|---|---|---|
| [Borders](cref:Meziantou.Framework.Geo.Maps.MapLayer.Borders) | polygons of the countries | `name`, `iso` (ISO 3166-1 alpha-2) |
| [StatesProvinces](cref:Meziantou.Framework.Geo.Maps.MapLayer.StatesProvinces) | polygons of the subdivisions | `name`, `iso` (ISO 3166-2), `country`, `admin_level` |
| [Cities](cref:Meziantou.Framework.Geo.Maps.MapLayer.Cities) | points of the populated places | `name`, `country`, `population`, `rank` (0 to 14), `capital` |
| [Rivers](cref:Meziantou.Framework.Geo.Maps.MapLayer.Rivers) | lines | `name` |
| [Lakes](cref:Meziantou.Framework.Geo.Maps.MapLayer.Lakes) | polygons | `name` |
| [Coastline](cref:Meziantou.Framework.Geo.Maps.MapLayer.Coastline) | lines | |
| [Land](cref:Meziantou.Framework.Geo.Maps.MapLayer.Land) | polygons cut to the surroundings of the region | |
| [Ocean](cref:Meziantou.Framework.Geo.Maps.MapLayer.Ocean) | polygons cut to the surroundings of the region | |
| [MarineAreas](cref:Meziantou.Framework.Geo.Maps.MapLayer.MarineAreas) | polygons of the seas, gulfs, bays and straits, cut to the surroundings of the region | `name`, `kind` (`sea`, `gulf`, `bay`, `strait`...), `scale_rank` (0 to 9) |
| [PhysicalRegions](cref:Meziantou.Framework.Geo.Maps.MapLayer.PhysicalRegions) | polygons of the mountain ranges, deserts, plateaus, islands..., cut to the surroundings of the region, and points of the capes and waterfalls | `name`, `kind` (`range/mtn`, `desert`, `island`, `cape`...), `scale_rank` (0 to 7) |

The `scale_rank` of the marine areas and physical regions is the importance Natural Earth gives them, from 0 for the most important: label the smallest ranks first, such as the seas and the mountain ranges of rank 0 to 3 on the map of a country. The `rank` of the cities goes the other way, from 0 to 14 for the largest places.

A layer is missing when its source has nothing in the region: a country without sea has no coastline, land or ocean. Antarctica has no borders or subdivisions: its map has the research stations as cities, and the land, coastline, ocean, seas and physical regions south of 60°S. Draw it with a projection centered on the South Pole, such as [AzimuthalEquidistantProjection](cref:Meziantou.Framework.Geo.AzimuthalEquidistantProjection): see [map of a polar region](../Charts/04-Gallery/09-Maps.md#map-of-a-polar-region). The metadata of the map holds the name of the region, its bounds, the date of its data and the attribution of its sources. The positions are longitudes and latitudes (WGS 84), and the layers are read as the features of [Meziantou.Framework.Geo](../Geo/01-Introduction.md).

### Bounds of a region

[Map.Bounds](cref:Meziantou.Framework.Geo.Maps.Map.Bounds) is the extent to give to a map of the region, not the box of everything the bundle holds:

- **A country**: the box of its main part, which is its largest polygon, the part that has its capital, and the parts less than 5 degrees from them. The remote parts are out of the bounds: French Guiana for France, Alaska and Hawaii for the United States.
- **A continent**: the box of the main parts of its countries. A few members that would stretch it are left out: Russia for Europe, and remote islands for Africa, Oceania and South America.
- **The world and Antarctica**: the box of every country and of Antarctica, and the area south of 60°S.

The bounds of a region that crosses the 180th meridian, such as Fiji, New Zealand, Russia or Oceania, have their west side east of their east side: see [GeoBounds.CrossesAntimeridian](cref:Meziantou.Framework.Geo.GeoBounds.CrossesAntimeridian).

The layers are not limited to the bounds:

| Layers | What they hold |
|---|---|
| Borders, StatesProvinces, Cities | every country, subdivision and city of the region, whole |
| Rivers, Lakes, Coastline, Land, Ocean, MarineAreas, PhysicalRegions | what is in the bounds, and in a box around each remote part: Alaska and Hawaii have their coastline and their rivers |

These boxes also hold the parts of the neighbors that are in them. For the members left out of the bounds of a continent, only the borders, subdivisions and cities go past the bounds. To draw a remote part, set the extent of the map to its box, such as `new GeoBounds(West: -161, South: 18, East: -154, North: 23)` for Hawaii.

## Storage

A bundle is stored in one of three [formats](04-Formats.md): a folder with a [FlatGeobuf](../Geo/04-Formats/09-FlatGeobuf.md) file per layer (the default), a folder with a GeoJSON file per layer, or one GeoPackage file. The API is the same in every format.

## Where the data comes from

The borders and subdivisions come from [OpenStreetMap](https://www.openstreetmap.org/), through [country-levels](https://github.com/hyperknot/country-levels): a bundle is under the [Open Database License](https://opendatacommons.org/licenses/odbl/), and the maps made from it must credit "© OpenStreetMap contributors". [Map.Attribution](cref:Meziantou.Framework.Geo.Maps.Map.Attribution) holds the text to show. The cities, rivers, lakes, coastline, land, ocean, marine areas and physical regions come from [Natural Earth](https://www.naturalearthdata.com/) at 1:10m, in the public domain: they are generalized for maps of a country or larger, not for maps of a city. The continents group the countries as the [Unicode CLDR](https://cldr.unicode.org/) regions do: North America includes Central America and the Caribbean, and Europe includes Russia.

## Next steps

- [Getting started](02-GettingStarted.md): load the map of a region and its layers.
- [Generating bundles](03-GeneratingBundles.md): build the bundles of the regions you need.
- [Formats](04-Formats.md): choose how the bundles are stored, read GeoPackage files, and convert a bundle.
- [Maps](../Charts/04-Gallery/09-Maps.md#map-of-a-region): draw the map of a region with `Meziantou.Framework.Charts`.
