using Meziantou.Framework.Geo.Maps.GeoPackage;
using Meziantou.Framework.Geo.Maps.Tool.Sources;

namespace Meziantou.Framework.Geo.Maps.Tool;

/// <summary>Builds the layers of a region and writes its map in one of the formats of Meziantou.Framework.Geo.Maps.</summary>
internal static class RegionBuilder
{
    public static readonly MapFormat[] AllFormats = [MapFormat.FlatGeobuf, MapFormat.GeoJson, GeoPackageMapFormat.Instance];

    public const string Attribution = "© OpenStreetMap contributors (ODbL): borders and subdivisions via country-levels. Cities, rivers, lakes, land, ocean, coastline, marine areas and physical regions: Natural Earth (public domain).";

    /// <summary>Builds the selected layers of a region. The borders are read even when they are not selected: they give the extent of the region.</summary>
    public static Dictionary<MapLayer, GeoFeatureCollection> BuildLayers(Region region, SourceSet sources, IReadOnlySet<MapLayer> selected, out GeoBounds? extent)
    {
        // The ISO codes in a fixed order, so that the bundles are the same from one run to the next
        var members = Regions.GetMembers(region, sources.Regions);
        var iso = members
            .SelectMany(member => member.Iso)
            .Select(code => code.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        var isoSet = iso.ToHashSet(StringComparer.Ordinal);

        var layers = new Dictionary<MapLayer, GeoFeatureCollection>();
        var borders = iso.Select(sources.CountryLevels.GetBorder).OfType<GeoFeature>().ToList();
        if (selected.Contains(MapLayer.Borders))
        {
            Add(layers, MapLayer.Borders, borders);
        }

        if (selected.Contains(MapLayer.StatesProvinces))
        {
            Add(layers, MapLayer.StatesProvinces, iso.SelectMany(code => GetSubdivisions(code, sources)));
        }

        var cities = sources.NaturalEarth.GetCities(isoSet);
        if (selected.Contains(MapLayer.Cities))
        {
            Add(layers, MapLayer.Cities, cities);
        }

        // The extent is the box of the main parts of the countries. The other layers are cut to the boxes of all their parts,
        // so that the remote ones, such as Alaska and Hawaii, have their coastline too
        var exclusions = region.ExtentExclusions ?? [];
        var capitals = cities
            .Where(city => city.Properties["capital"] is true)
            .ToLookup(city => (string)city.Properties["country"]!, city => ((GeoPoint)city.Geometry!).Position, StringComparer.OrdinalIgnoreCase);
        var shownCapitals = new List<GeoPosition>();
        var mainBoxes = new List<GeoBounds>();
        var remoteBoxes = new List<GeoBounds>();
        foreach (var border in borders)
        {
            var code = (string)border.Properties["iso"]!;
            if (exclusions.Contains(code, StringComparer.OrdinalIgnoreCase))
                continue;

            shownCapitals.AddRange(capitals[code]);
            var countryBoxes = GeoBoxes.GetCountryBoxes(border.Geometry!, [.. capitals[code]]);
            mainBoxes.AddRange(countryBoxes.Take(1));
            remoteBoxes.AddRange(countryBoxes.Skip(1));
        }

        // A member without border, such as Antarctica, has a fixed extent
        mainBoxes.AddRange(members.Select(member => member.Extent).OfType<GeoBounds>());
        extent = mainBoxes.Count == 0 ? null : GeoBoxes.Union(mainBoxes);
        if (extent is { } regionBounds)
        {
            // A map of the region must show the capitals of its countries: the build fails otherwise
            foreach (var capital in shownCapitals)
            {
                if (!regionBounds.Contains(capital))
                    throw new InvalidOperationException($"The capital at {capital} is out of the bounds of {region.Name}, {regionBounds}.");
            }

            var boxes = GeoBoxes.GetClipBoxes([regionBounds, .. remoteBoxes]);
            if (selected.Contains(MapLayer.Rivers))
            {
                Add(layers, MapLayer.Rivers, sources.NaturalEarth.GetRivers(boxes));
            }

            if (selected.Contains(MapLayer.Lakes))
            {
                Add(layers, MapLayer.Lakes, sources.NaturalEarth.GetLakes(boxes));
            }

            if (selected.Contains(MapLayer.MarineAreas))
            {
                Add(layers, MapLayer.MarineAreas, sources.NaturalEarth.GetMarineAreas(boxes));
            }

            if (selected.Contains(MapLayer.PhysicalRegions))
            {
                Add(layers, MapLayer.PhysicalRegions, sources.NaturalEarth.GetPhysicalRegions(boxes));
            }

            // Without ocean in the boxes, the land is the whole boxes: it is left out, as the coastline. The ocean is cut even
            // when it is not selected, to know whether the land and the coastline are
            if (selected.Contains(MapLayer.Ocean) || selected.Contains(MapLayer.Land) || selected.Contains(MapLayer.Coastline))
            {
                var ocean = sources.BaseLayers.GetOcean(boxes);
                if (ocean.Count > 0)
                {
                    if (selected.Contains(MapLayer.Ocean))
                    {
                        Add(layers, MapLayer.Ocean, ocean);
                    }

                    if (selected.Contains(MapLayer.Land))
                    {
                        Add(layers, MapLayer.Land, sources.BaseLayers.GetLand(boxes));
                    }

                    if (selected.Contains(MapLayer.Coastline))
                    {
                        Add(layers, MapLayer.Coastline, sources.BaseLayers.GetCoastline(boxes));
                    }
                }
            }
        }

        return layers;
    }

    /// <summary>Writes the map of a region in a format, and returns its path: a folder for the folder formats, a file for GeoPackage.</summary>
    public static string Write(Region region, Dictionary<MapLayer, GeoFeatureCollection> layers, GeoBounds? bounds, MapFormat format, string directory, DateTimeOffset? date)
    {
        var path = format.GetPath(directory, region.Key);
        var metadata = new MapMetadata(region.Key)
        {
            Name = region.Name,
            Attribution = Attribution,
            Bounds = bounds,
            LastModified = date,
            Sources =
            [
                new MapSource("country-levels", new Uri("https://github.com/hyperknot/country-levels"), "ODbL-1.0"),
                new MapSource("Nominatim", new Uri("https://nominatim.openstreetmap.org/"), "ODbL-1.0"),
                new MapSource("Natural Earth", new Uri("https://www.naturalearthdata.com/"), "public domain"),
            ],
        };
        format.Write(path, metadata, layers);

        // The folder of a map holds the map only, as its package has every file of the folder: what an older version of the tool
        // or a build that was stopped left there is deleted
        if (Directory.Exists(path))
        {
            var names = layers.Keys.Select(layer => MapProjectWriter.GetResourceName(format, layer)).Append("metadata.json").ToHashSet(StringComparer.Ordinal);
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos().Where(entry => !names.Contains(entry.Name)).ToList())
            {
                if (entry is DirectoryInfo subdirectory)
                {
                    subdirectory.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }

        // A map of the region in another format is replaced too, once the new one is written, so that the folder holds one map
        // per region. The folder formats share the folder, whose files they replace
        foreach (var other in AllFormats)
        {
            var otherPath = other.GetPath(directory, region.Key);
            if (string.Equals(otherPath, path, StringComparison.Ordinal))
                continue;

            if (Directory.Exists(otherPath))
            {
                Directory.Delete(otherPath, recursive: true);
            }
            else if (File.Exists(otherPath))
            {
                File.Delete(otherPath);
            }
        }

        return path;
    }

    // The subdivisions of country-levels and of the backfill: a code that is in both would be drawn twice, so the build fails
    private static List<GeoFeature> GetSubdivisions(string country, SourceSet sources)
    {
        var subdivisions = sources.CountryLevels.GetSubdivisions(country).Concat(sources.Backfill.GetSubdivisions(country)).ToList();
        var duplicates = subdivisions.GroupBy(feature => (string?)feature.Properties["iso"], StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => $"{group.Key} ({string.Join(", ", group.Select(feature => feature.Properties["name"]))})").ToList();
        if (duplicates.Count > 0)
            throw new InvalidOperationException($"The subdivisions of {country} have the same code twice: {string.Join("; ", duplicates)}.");

        return subdivisions;
    }

    private static void Add(Dictionary<MapLayer, GeoFeatureCollection> layers, MapLayer layer, IEnumerable<GeoFeature> features)
    {
        var collection = new GeoFeatureCollection(features) { Name = layer.ToString() };
        if (collection.Count > 0)
        {
            layers[layer] = collection;
        }
    }
}
