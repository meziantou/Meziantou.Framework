using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Geo.Maps.GeoPackage;
using Microsoft.Data.Sqlite;

namespace Meziantou.Framework.Geo.Maps.Fuzz;

/// <summary>
/// A map opens or throws a <see cref="FormatException"/>, and its layers load or throw a <see cref="FormatException"/>:
/// nothing else escapes for an invalid file. What is read can be written in the same format, and the writer is stable:
/// opening what it wrote and writing it again gives the same map.
/// </summary>
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The table and column names are constants of the fuzz project; the fuzzed values are parameters")]
public static class GeoMapsFuzzTargets
{
    private const string TemplateTable = "borders";

    // The columns of the template GeoPackage, with each declared type the reader converts
    private static readonly string[] TemplateColumns = ["name", "flag", "count", "big", "ratio", "date", "data", "tiny", "small", "single", "real"];

    private static readonly string[] JsonTokens =
    [
        "{", "}", "[", "]", ":", ",", "\"", "null", "true", "false", "-0", "1e308", "1e400", "-1e400", "\\ud800", "\\u0000", "\"region\"", "\"name\"", "\"attribution\"", "\"bounds\"", "\"lastModified\"", "\"layers\"",
        "\"sources\"", "\"url\"", "\"license\"", "\"2024-02-29T13:45:00.123Z\"", "\"0001-01-01T00:00:00+14:00\"", "\"9999-12-31T23:59:59-14:00\"", "\"https://example.com/\"", "\"Borders\"",
    ];

    private static readonly string[] GeoPackageTokens =
    [
        "GP\u0000\u0001æ\u0010\u0000\u0000", "GP\u0000\u0003æ\u0010\u0000\u0000", "GP\u0000\u0011", "GP\u0000!", "\u0001\u0001\u0000\u0000\u0000", "\u0001\u0003\u0000\u0000\u0000", "\u0001\u0007\u0000\u0000\u0000",
        "\u0000\u0000\u0000\u0000\u0000\u0000ø\u007F", "ÿÿÿ\u007F",
    ];

    // The sides of the boxes and the positions: both sides of the 180th meridian, and around the features of the template
    private static readonly double[] Longitudes = [0, 1, 2, 4, 5, 10, 20, 30, 90, 178, 179, 180, -180, -179, -178, -90];
    private static readonly double[] Latitudes = [-90, -20, -10, -1, 0, 1, 2, 3, 4, 5, 10, 20, 25, 30, 60, 90];

    private static readonly string[] WriteTokens = ["fid", "geom", "FID", "Geom", "name", "Name", "\0", "\"", "\"\"", "'", "\\", "a", "A", "\u00E9", "\u00C9", "\uFFFD", "2024-02-29", "$p0", "capital", "rank", "population"];

    private static readonly Lazy<byte[]> Template = new(CreateTemplate);

    private static readonly byte[][] GeoPackageTokens2 = FuzzDictionary.Binary([.. GeoPackageTokens, .. JsonTokens]);

    /// <summary>
    /// <c>data</c>: the <c>metadata.json</c> file of a folder map. The map opens or throws a <see cref="FormatException"/>,
    /// and the metadata written back reads as the same metadata.
    /// </summary>
    [FuzzTarget("geo-maps-metadata")]
    [FuzzSeedSource(nameof(GetMetadataSeeds))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void MetadataTarget(ReadOnlySpan<byte> data)
    {
        using var directory = new TemporaryFolder();
        var path = Path.Combine(directory.Path, "region");
        Directory.CreateDirectory(path);
        File.WriteAllBytes(Path.Combine(path, "metadata.json"), data.ToArray());

        Map map;
        try
        {
            map = MapFormat.GeoJson.Open(path);
        }
        catch (FormatException)
        {
            return;
        }

        FuzzAssert.Equal(0, map.Layers.Count, "A folder without layer files has layers");
        _ = map.Bounds;
        _ = map.Name;
        AssertStable(map, MapFormat.GeoJson, Path.Combine(directory.Path, "first"), Path.Combine(directory.Path, "second"));
    }

    /// <summary>
    /// <c>geometryKind, column, valueKind, metadataLength (2 bytes, little-endian), metadata, valueLength, value, geometry</c>:
    /// a GeoPackage map written by <see cref="GeoPackageMapFormat"/>, whose metadata, geometry of its first feature and
    /// value of the column <c>TemplateColumns[column]</c> of that feature are replaced (an empty metadata keeps the metadata
    /// of the template). <c>geometryKind</c> stores the
    /// geometry as a blob (0), a text, an integer or NULL; <c>valueKind</c> stores the value as a text (0), an integer, a
    /// real (NULL for NaN, which SQLite does not store), a blob or NULL. The map opens and its layers load, or they throw a <see cref="FormatException"/>. A bounded
    /// load gives the features of a full load that intersect the box, which the last two bytes of the input give and which
    /// can cross the 180th meridian (it can miss the feature whose geometry has a stored envelope smaller than itself, as the
    /// reader skips it without decoding it), and the map written back is stable.
    /// </summary>
    [FuzzTarget("geo-maps-geopackage")]
    [FuzzSeedSource(nameof(GetGeoPackageSeeds))]
    [FuzzDictionary(nameof(GeoPackageTokens2))]
    internal static void GeoPackageTarget(ReadOnlySpan<byte> data)
    {
        // The last bytes are also those of the geometry, so that the layout of the inputs does not depend on the box
        var randomBox = data.Length < 2 ? new GeoBounds(178, -20, -178, 0) : CreateBox(data[^1], data[^2]);
        var geometryKind = FuzzReader.ReadByte(ref data) % 4;
        var column = FuzzReader.Pick(TemplateColumns, FuzzReader.ReadByte(ref data));
        var valueKind = FuzzReader.ReadByte(ref data) % 5;
        var metadataLength = FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8);
        var metadata = Take(ref data, metadataLength);
        var value = Take(ref data, FuzzReader.ReadByte(ref data));
        var geometry = data.ToArray();

        using var directory = new TemporaryFolder();
        var path = Path.Combine(directory.Path, "region.gpkg");
        File.WriteAllBytes(path, Template.Value);
        using (var connection = Open(path))
        {
            // Without metadata, the map keeps the metadata of the template
            if (!metadata.IsEmpty)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "UPDATE gpkg_metadata SET metadata = $metadata";
                command.Parameters.AddWithValue("$metadata", FuzzText.Decode(metadata));
                command.ExecuteNonQuery();
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"UPDATE \"{TemplateTable}\" SET geom = $geometry, \"{column}\" = $value WHERE fid = (SELECT MIN(fid) FROM \"{TemplateTable}\")";
                command.Parameters.AddWithValue("$geometry", geometryKind switch
                {
                    0 => (object)geometry,
                    1 => FuzzText.Decode(geometry),
                    2 => DBNull.Value,
                    _ => ReadInt64(geometry),
                });
                command.Parameters.AddWithValue("$value", valueKind switch
                {
                    0 => (object)FuzzText.Decode(value),
                    1 => ReadInt64(value),
                    2 => BitConverter.Int64BitsToDouble(ReadInt64(value)) is var number && !double.IsNaN(number) ? number : DBNull.Value,
                    3 => value.ToArray(),
                    _ => DBNull.Value,
                });
                command.ExecuteNonQuery();
            }
        }

        Map map;
        try
        {
            map = GeoPackageMapFormat.Instance.Open(path);
        }
        catch (FormatException)
        {
            return;
        }

        var layers = new Dictionary<MapLayer, GeoFeatureCollection>();
        try
        {
            foreach (var layer in map.Layers)
            {
                layers[layer] = map.Load(layer);
            }

            _ = map.Bounds;
        }
        catch (FormatException)
        {
            return;
        }

        foreach (var (layer, features) in layers)
        {
            foreach (var feature in features)
            {
                Exercise(feature);
            }

            // The replaced feature is the first one, as the rows are read in the order of their identifiers
            var canMissFeatures = geometryKind is 0 && MapFormat.GetLayerName(layer) is TemplateTable && features is [{ Geometry: { } replaced }, ..] && !IsInEnvelope(replaced, geometry);
            AssertBoundedLoad(map, layer, features, new GeoBounds(0, 0, 10, 10), canMissFeatures);
            AssertBoundedLoad(map, layer, features, randomBox, canMissFeatures);
        }

        if (!layers.Values.SelectMany(features => features).All(feature => feature.Geometry is null || IsFinite(feature.Geometry)))
            return;

        AssertStable(map, GeoPackageMapFormat.Instance, Path.Combine(directory.Path, "first.gpkg"), Path.Combine(directory.Path, "second.gpkg"));
    }

    /// <summary>
    /// <c>format, previousFormat, longitudes, latitudes</c>, then the features: <c>longitude, latitude, valueKind,
    /// nameLength, name, valueLength, value</c>, where the first bit of <c>valueKind</c> adds the property to the previous
    /// feature. The features are written over a map in <c>previousFormat</c> (none for 3). When they cannot be, with an
    /// <see cref="ArgumentException"/>, the files are the ones of the previous map, byte for byte; else the map has the
    /// features and the names of their properties, a bounded load gives the features that intersect the box of
    /// <c>longitudes</c> and <c>latitudes</c>, the map written back is stable, and no temporary file is left.
    /// </summary>
    [FuzzTarget("geo-maps-write")]
    [FuzzSeedSource(nameof(GetWriteSeeds))]
    [FuzzDictionary(nameof(WriteTokens))]
    internal static void WriteTarget(ReadOnlySpan<byte> data)
    {
        MapFormat[] formats = [MapFormat.FlatGeobuf, MapFormat.GeoJson, GeoPackageMapFormat.Instance];
        var format = FuzzReader.Pick(formats, FuzzReader.ReadByte(ref data));
        var previousFormat = formats.ElementAtOrDefault(FuzzReader.ReadByte(ref data) % 4);
        var box = CreateBox(FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data));
        var features = ReadFeatures(data);

        using var directory = new TemporaryFolder();
        previousFormat?.Write(previousFormat.GetPath(directory.Path, "region"), new MapMetadata("region") { Name = "Previous" }, new Dictionary<MapLayer, GeoFeatureCollection>
        {
            [MapLayer.Borders] = [new GeoFeature(new GeoPoint(new(1, 1)))],
            [MapLayer.Lakes] = [new GeoFeature(new GeoPoint(new(2, 2)))],
        });
        var before = Snapshot(directory.Path);

        var path = format.GetPath(directory.Path, "region");
        var layers = new Dictionary<MapLayer, GeoFeatureCollection> { [MapLayer.Borders] = [new GeoFeature(new GeoPoint(new(3, 3)))], [MapLayer.Rivers] = features };
        try
        {
            format.Write(path, new MapMetadata("region") { Name = "New" }, layers);
        }
        catch (ArgumentException)
        {
            FuzzAssert.Equal(before, Snapshot(directory.Path), "A map that cannot be written changes the files of the previous map");
            return;
        }

        FuzzAssert.False(Directory.EnumerateFileSystemEntries(directory.Path, "*", SearchOption.AllDirectories).Any(entry => Path.GetFileName(entry).Contains("tmp", StringComparison.Ordinal)), "A temporary file is left");
        var map = format.Open(path);
        FuzzAssert.Equal("New", map.Name, "The map read is not the one written");
        FuzzAssert.Equal("Borders, Rivers", string.Join(", ", map.Layers), "The layers read are not the ones written");
        var actual = map.Load(MapLayer.Rivers);

        // An unpaired surrogate, which UTF-8 cannot encode, is replaced
        if (!features.SelectMany(feature => feature.Properties.Keys).Any(HasUnpairedSurrogate))
        {
            FuzzAssert.Equal(DescribeNames(features), DescribeNames(actual), "The features read are not the ones written");
        }

        AssertBoundedLoad(map, MapLayer.Rivers, actual, box);
        AssertStable(map, format, format.GetPath(directory.Path, "first"), format.GetPath(directory.Path, "second"));

        // FlatGeobuf orders the features along its index, and gives an altitude to all the positions of a layer or to none
        static string DescribeNames(IEnumerable<GeoFeature> features) => string.Join('\n', features
            .Select(feature => DescribePosition(((GeoPoint)feature.Geometry!).Position) + "; " + string.Join("; ", feature.Properties.Where(property => property.Value is not null).Select(property => FuzzAssert.Format(property.Key)).Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal));

        static string DescribePosition(GeoPosition position) => string.Create(CultureInfo.InvariantCulture, $"{position.Longitude:R} {position.Latitude:R}");
    }

    private static GeoFeatureCollection ReadFeatures(ReadOnlySpan<byte> data)
    {
        const int MaxProperties = 100;

        var features = new List<(GeoPosition Position, Dictionary<string, object?> Properties)>();
        for (var i = 0; i < MaxProperties && !data.IsEmpty; i++)
        {
            var longitude = FuzzReader.Pick(Longitudes, FuzzReader.ReadByte(ref data));
            var latitudeByte = FuzzReader.ReadByte(ref data);
            var latitude = FuzzReader.Pick(Latitudes, latitudeByte);
            var kind = FuzzReader.ReadByte(ref data);
            var name = FuzzText.Decode(Take(ref data, FuzzReader.ReadByte(ref data)));
            var value = Take(ref data, FuzzReader.ReadByte(ref data));
            if (features.Count is 0 || (kind & 1) == 0)
            {
                var position = (latitudeByte >> 4) switch
                {
                    1 => new GeoPosition(longitude, latitude, 100),
                    2 => new GeoPosition(longitude, latitude) { Measure = 1 },
                    3 => new GeoPosition(double.NaN, latitude),
                    _ => new GeoPosition(longitude, latitude),
                };
                features.Add((position, new Dictionary<string, object?>(StringComparer.Ordinal)));
            }

            features[^1].Properties[name] = ((kind >> 1) % 9) switch
            {
                0 => FuzzText.Decode(value),
                1 => (int)ReadInt64(value),
                2 => ReadInt64(value),
                3 => value.Length % 2 == 0,
                4 => BitConverter.Int64BitsToDouble(ReadInt64(value)) is var number && double.IsFinite(number) ? number : 0.5,
                5 => DateOnly.FromDayNumber((int)((ulong)ReadInt64(value) % (ulong)(DateOnly.MaxValue.DayNumber + 1))),
                6 => new DateTimeOffset((long)((ulong)ReadInt64(value) % (ulong)DateTimeOffset.MaxValue.Ticks), TimeSpan.Zero),
                7 => value.ToArray(),
                _ => null,
            };
        }

        return [.. features.Select(feature => new GeoFeature(new GeoPoint(feature.Position), feature.Properties))];
    }

    // The paths and the content of the files of a folder
    private static string Snapshot(string path) => string.Join('\n', Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(entry => Path.GetRelativePath(path, entry) + " " + (File.Exists(entry) ? Convert.ToHexString(File.ReadAllBytes(entry)) : "")));

    private static GeoBounds CreateBox(byte longitudes, byte latitudes)
    {
        var (south, north) = (Latitudes[latitudes & 15], Latitudes[latitudes >> 4]);
        return new GeoBounds(Longitudes[longitudes & 15], Math.Min(south, north), Longitudes[longitudes >> 4], Math.Max(south, north));
    }

    /// <summary>
    /// Gets a value that indicates whether the envelope stored with the blob of a geometry, if it has one that can be its
    /// bounds, contains the geometry.
    /// </summary>
    private static bool IsInEnvelope(GeoGeometry geometry, ReadOnlySpan<byte> blob)
    {
        // The header is 8 bytes, with the byte order and the type of the envelope in the flags, then minx, maxx, miny and maxy
        if (blob.Length < 40 || ((blob[3] >> 1) & 0b111) is 0)
            return true;

        Span<double> envelope = stackalloc double[4];
        for (var i = 0; i < envelope.Length; i++)
        {
            var value = blob.Slice(8 + (i * sizeof(double)), sizeof(double));
            envelope[i] = (blob[3] & 1) is 0 ? BinaryPrimitives.ReadDoubleBigEndian(value) : BinaryPrimitives.ReadDoubleLittleEndian(value);
        }

        var (minX, maxX, minY, maxY) = (envelope[0], envelope[1], envelope[2], envelope[3]);
        return geometry.GetPositions().All(position => position.Longitude >= minX && position.Longitude <= maxX && position.Latitude >= minY && position.Latitude <= maxY);
    }

    private static void AssertBoundedLoad(Map map, MapLayer layer, IEnumerable<GeoFeature> features, GeoBounds box, bool canMissFeatures = false)
    {
        var expected = features.Where(feature => feature.Geometry?.GetBounds() is { } bounds && box.Intersects(bounds)).Select(Describe).Order(StringComparer.Ordinal).ToList();
        var actual = map.Load(layer, box).Select(Describe).Order(StringComparer.Ordinal).ToList();
        if (canMissFeatures)
        {
            FuzzAssert.True(actual.TrueForAll(expected.Contains), $"A bounded load of the {layer} layer gives features that do not intersect {box}");
            return;
        }

        FuzzAssert.Equal(string.Join('\n', expected), string.Join('\n', actual), $"A bounded load of the {layer} layer does not give the features that intersect {box}");
    }

    private static bool HasUnpairedSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsSurrogatePair(text, i))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Writes the map, opens it and writes it again: both maps must be the same.</summary>
    private static void AssertStable(Map map, MapFormat format, string firstPath, string secondPath)
    {
        format.Write(firstPath, map);
        var first = format.Open(firstPath);
        FuzzAssert.Equal(DescribeMetadata(map.Metadata, withDate: false), DescribeMetadata(first.Metadata, withDate: false), "The metadata written is not read back as the metadata");
        FuzzAssert.Equal(string.Join(',', map.Layers), string.Join(',', first.Layers), "The layers written are not read back");
        if (map.Metadata.LastModified is { } date)
        {
            FuzzAssert.True(first.Metadata.LastModified is { } read && Math.Abs((read - date).TotalMilliseconds) < 1, "The date written is not read back to the millisecond");
        }

        format.Write(secondPath, first);
        var second = format.Open(secondPath);
        FuzzAssert.Equal(DescribeMetadata(first.Metadata, withDate: true), DescribeMetadata(second.Metadata, withDate: true), "Writing the metadata read from the output of the writer gives other metadata");
        foreach (var layer in first.Layers)
        {
            FuzzAssert.Equal(Describe(first.Load(layer)), Describe(second.Load(layer)), $"Writing the {layer} layer read from the output of the writer gives another layer");
        }
    }

    // Called once, during the first input of the target: it cannot use the folder of the input
    private static byte[] CreateTemplate()
    {
        var directory = Directory.CreateTempSubdirectory("mfw-geo-maps-fuzz-template-");
        try
        {
            return CreateTemplate(Path.Combine(directory.FullName, "template.gpkg"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static byte[] CreateTemplate(string path)
    {
        var square = new GeoPolygon([[new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 0)]]);
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = "Square",
            ["flag"] = true,
            ["count"] = 42,
            ["big"] = long.MaxValue,
            ["ratio"] = 0.5,
            ["date"] = new DateTimeOffset(2024, 2, 29, 13, 45, 0, TimeSpan.Zero),
            ["data"] = new byte[] { 1, 2, 3 },
        };
        var borders = new GeoFeatureCollection
        {
            new GeoFeature(square, properties),
            new GeoFeature(new GeoPolygon([[new(20, 20), new(30, 20), new(30, 30), new(20, 20)]]), new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "Triangle" }),
        };
        var cities = new GeoFeatureCollection { new GeoFeature(new GeoPoint(new GeoPosition(2, 2)), new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "City" }), new GeoFeature(new GeoPoint(new GeoPosition(180, -17))), new GeoFeature(new GeoPoint(new GeoPosition(-179, -16))), new GeoFeature(new GeoLineString([new(177, 0), new(179, 1)])) };
        var metadata = new MapMetadata("template") { Name = "Template", Attribution = "None", Sources = [new MapSource("Test", new Uri("https://example.com/"), "CC0")] };
        GeoPackageMapFormat.Instance.Write(path, metadata, new Dictionary<MapLayer, GeoFeatureCollection> { [MapLayer.Borders] = borders, [MapLayer.Cities] = cities });

        // The triggers of the R-tree call the functions of GeoPackage (ST_IsEmpty, ...), which SQLite does not have; the
        // other declared types are those of files written by other tools
        using (var connection = Open(path))
        {
            var triggers = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'trigger'";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    triggers.Add(reader.GetString(0));
                }
            }

            foreach (var statement in triggers.Select(trigger => $"DROP TRIGGER \"{trigger}\"").Concat(new[] { "tiny TINYINT", "small SMALLINT", "single FLOAT", "real REAL" }.Select(definition => $"ALTER TABLE \"{TemplateTable}\" ADD COLUMN {definition}")))
            {
                using var command = connection.CreateCommand();
                command.CommandText = statement;
                command.ExecuteNonQuery();
            }

            // The target replaces the geometry of the first feature, and no trigger updates the index: its entry is the whole
            // world, so that the index never hides the new geometry
            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"UPDATE \"rtree_{TemplateTable}_geom\" SET minx = -180, maxx = 180, miny = -90, maxy = 90 WHERE id = (SELECT MIN(fid) FROM \"{TemplateTable}\")";
                FuzzAssert.Equal(1, command.ExecuteNonQuery(), "The template has no index entry for its first feature");
            }
        }

        return File.ReadAllBytes(path);
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> data, int length)
    {
        var result = data[..Math.Min(length, data.Length)];
        data = data[result.Length..];
        return result;
    }

    private static long ReadInt64(ReadOnlySpan<byte> data)
    {
        Span<byte> bytes = stackalloc byte[8];
        data[..Math.Min(8, data.Length)].CopyTo(bytes);
        return BinaryPrimitives.ReadInt64LittleEndian(bytes);
    }

    private static bool IsFinite(GeoGeometry geometry) => geometry.GetPositions().All(position => double.IsFinite(position.Longitude) && double.IsFinite(position.Latitude) && (position.Altitude is not { } altitude || double.IsFinite(altitude)) && (position.Measure is not { } measure || double.IsFinite(measure)));

    /// <summary>
    /// Describes a geometry as its WKT, or as its type and positions when a position is not finite: the WKB of a
    /// GeoPackage can hold such positions, which the reader keeps and the WKT writer rejects.
    /// </summary>
    private static string DescribeGeometry(GeoGeometry? geometry) => geometry switch
    {
        null => "null",
        _ when IsFinite(geometry) => WellKnownText.Format(geometry),
        _ => geometry.Type + "(" + string.Join(", ", geometry.GetPositions().Select(position => string.Create(CultureInfo.InvariantCulture, $"{position.Longitude:R} {position.Latitude:R} {position.Altitude:R} {position.Measure:R}"))) + ")",
    };

    private static void Exercise(GeoFeature feature)
    {
        if (feature.Geometry is not { } geometry)
            return;

        var positions = geometry.GetPositions().ToList();
        FuzzAssert.Equal(positions.Count is 0, geometry.IsEmpty, "IsEmpty does not match the positions of the geometry");
        FuzzAssert.Equal(positions.Count is 0, geometry.GetBounds() is null, "GetBounds does not match the positions of the geometry");
        _ = geometry.LabelPosition;
    }

    private static string DescribeMetadata(MapMetadata metadata, bool withDate)
    {
        var builder = new StringBuilder();
        builder.Append("Region: ").Append(FuzzAssert.Format(metadata.Region)).Append('\n');
        builder.Append("Name: ").Append(FuzzAssert.Format(metadata.Name)).Append('\n');
        builder.Append("Attribution: ").Append(FuzzAssert.Format(metadata.Attribution)).Append('\n');
        builder.Append("Bounds: ").Append(metadata.Bounds is { } bounds ? string.Create(CultureInfo.InvariantCulture, $"{bounds.West:R} {bounds.South:R} {bounds.East:R} {bounds.North:R}") : "none").Append('\n');
        if (withDate)
        {
            builder.Append("LastModified: ").Append(metadata.LastModified?.ToString("O", CultureInfo.InvariantCulture)).Append('\n');
        }

        foreach (var source in metadata.Sources)
        {
            builder.Append("Source: ").Append(FuzzAssert.Format(source.Name)).Append(' ').Append(FuzzAssert.Format(source.Url?.OriginalString)).Append(' ').Append(FuzzAssert.Format(source.License)).Append('\n');
        }

        return builder.ToString();
    }

    private static string Describe(IEnumerable<GeoFeature> features) => string.Join('\n', features.Select(Describe));

    private static string Describe(GeoFeature feature)
    {
        var builder = new StringBuilder();
        builder.Append(DescribeGeometry(feature.Geometry));
        foreach (var (name, value) in feature.Properties.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            builder.Append("; ").Append(name).Append(" = ").Append(value?.GetType().Name).Append(' ').Append(FuzzAssert.Format(value switch
            {
                byte[] bytes => Convert.ToHexString(bytes),
                double number => number.ToString("R", CultureInfo.InvariantCulture),
                float number => number.ToString("R", CultureInfo.InvariantCulture),
                IFormattable formattable => formattable.ToString(format: null, CultureInfo.InvariantCulture),
                _ => value?.ToString(),
            }));
        }

        return builder.ToString();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMetadataSeeds()
    {
        yield return FuzzSeed.FromText("full", """{"region":"CH","name":"Switzerland","attribution":"© OpenStreetMap contributors","bounds":[5.9,45.8,10.5,47.8],"lastModified":"2024-02-29T13:45:00.123Z","layers":{"Borders":1},"sources":[{"name":"country-levels","url":"https://example.com/","license":"ODbL"}]}""");
        yield return FuzzSeed.FromText("minimal", """{"region":"world"}""");
        yield return FuzzSeed.FromText("empty", "{}");
        yield return FuzzSeed.FromText("offset", """{"lastModified":"2024-02-29T13:45:00+05:30","sources":[{"name":"a"},{"url":"relative"},null]}""");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGeoPackageSeeds()
    {
        var metadata = Encoding.UTF8.GetBytes("""{"region":"region","name":"Region","bounds":[0,0,40,40],"lastModified":"2024-02-29T13:45:00.123Z","sources":[{"name":"Test"}]}""");
        byte[] length = [(byte)metadata.Length, (byte)(metadata.Length >> 8)];

        var polygon = ToGeoPackage(new GeoPolygon([[new(0, 0), new(5, 0), new(5, 5), new(0, 0)]]), envelope: true);
        var point = ToGeoPackage(new GeoPoint(new GeoPosition(1, 1)), envelope: false);
        byte[] text = Encoding.UTF8.GetBytes("text");
        yield return ("polygon", [0, 0, 0, .. length, .. metadata, (byte)text.Length, .. text, .. polygon]);
        yield return ("point-integer", [0, 2, 1, .. length, .. metadata, 8, 1, 2, 3, 4, 5, 6, 7, 8, .. point]);
        yield return ("real", [0, 4, 2, .. length, .. metadata, 8, 0, 0, 0, 0, 0, 0, 0xF0, 0x3F, .. polygon]);
        yield return ("tiny", [0, 7, 1, .. length, .. metadata, 1, 0x80, .. polygon]);
        yield return ("date", [0, 5, 0, .. length, .. metadata, 10, .. "2024-02-29"u8, .. polygon]);
        yield return ("blob", [0, 6, 3, .. length, .. metadata, 2, 0xFF, 0x00, .. polygon]);
        yield return ("null", [2, 0, 4, 0, 0, 0]);
        yield return ("empty-flag", [0, 0, 4, 0, 0, 0, .. "GP\u0000\u0011"u8, 0xE6, 0x10, 0, 0]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWriteSeeds()
    {
        // The box from 178 to -178, and from 20°S to 25°N
        const byte BoxLongitudes = 0xE9;
        const byte BoxLatitudes = 0xC1;
        for (byte format = 0; format < 3; format++)
        {
            var name = format switch { 0 => "flatgeobuf", 1 => "geojson", _ => "geopackage" };
            yield return (name + "-valid", [format, 0, BoxLongitudes, BoxLatitudes, .. Feature(11, 2, 0, "name", "Suva"u8), .. Feature(0, 0, 3, "rank", [1]), .. Feature(13, 0x22, 5, "population", [1, 2, 3, 4, 5]), .. Feature(5, 0x15, 10, "founded", [0, 0, 11])]);
            yield return (name + "-mixed", [format, 1, BoxLongitudes, BoxLatitudes, .. Feature(10, 2, 10, "value", [1]), .. Feature(12, 2, 0, "value", "a"u8), .. Feature(1, 2, 8, "number", [0, 0, 0, 0, 0, 0, 0xF0, 0x3F]), .. Feature(1, 2, 2, "number", [1])]);
            yield return (name + "-new", [format, 3, 0x40, 0x84, .. Feature(1, 5, 14, "data", [1, 2]), .. Feature(1, 5, 12, "date", [0, 0, 0, 0, 0, 0, 1])]);
            yield return (name + "-reserved-name", [format, 2, BoxLongitudes, BoxLatitudes, .. Feature(1, 5, 0, "fid", "a"u8)]);
            yield return (name + "-null-character", [format, 2, BoxLongitudes, BoxLatitudes, .. Feature(1, 5, 0, "a\0b", "a"u8)]);
            yield return (name + "-nan", [format, format, BoxLongitudes, BoxLatitudes, .. Feature(1, 0x35, 0, "name", "a"u8)]);
        }

        static byte[] Feature(byte longitude, byte latitude, byte kind, string name, ReadOnlySpan<byte> value)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            return [longitude, latitude, kind, (byte)nameBytes.Length, .. nameBytes, (byte)value.Length, .. value];
        }
    }

    // GP, version 0, little-endian with an optional envelope [minx, maxx, miny, maxy], SRS 4326, then the WKB
    private static byte[] ToGeoPackage(GeoGeometry geometry, bool envelope)
    {
        var bounds = geometry.GetBounds()!.Value;
        var header = new List<byte> { (byte)'G', (byte)'P', 0, (byte)(envelope ? 0b11 : 0b01), 0xE6, 0x10, 0, 0 };
        if (envelope)
        {
            foreach (var value in new[] { bounds.West, bounds.East, bounds.South, bounds.North })
            {
                header.AddRange(BitConverter.GetBytes(value));
            }
        }

        return [.. header, .. WellKnownBinary.Write(geometry)];
    }

    /// <summary>
    /// The empty folder of the current thread, emptied again when disposed: an input does not nest another one. The files
    /// of every input have the same paths. Microsoft.Data.Sqlite keeps a pool group per connection string, even without
    /// pooling, and from the fourth minute a timer removes the unused groups every 30 seconds, in a time quadratic in
    /// their number, under the lock that opening a connection takes. With a new folder per input, the hundreds of
    /// thousands of connection strings of a campaign stalled the input running at the fifth minute for 20 to 35 seconds.
    /// </summary>
    private sealed class TemporaryFolder : IDisposable
    {
        private const string SharedMemoryPath = "/dev/shm";

        [ThreadStatic]
        private static string? s_path;

        public TemporaryFolder()
        {
            Path = s_path ??= Create();
            Clear();
        }

        public string Path { get; }

        public void Dispose() => Clear();

        // /dev/shm is a file system in memory, where the syncs of SQLite cost nothing
        private static string Create()
        {
            var path = CreateInSharedMemory() ?? Directory.CreateTempSubdirectory("mfw-geo-maps-fuzz-").FullName;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Delete(path);
            return path;
        }

        // null when there is no /dev/shm or it cannot be written (read-only mount, no permission)
        private static string? CreateInSharedMemory()
        {
            if (!Directory.Exists(SharedMemoryPath))
                return null;

            try
            {
                return Directory.CreateDirectory(System.IO.Path.Combine(SharedMemoryPath, "mfw-geo-maps-fuzz-" + Guid.NewGuid().ToString("N"))).FullName;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private void Clear()
        {
            foreach (var directory in Directory.EnumerateDirectories(Path))
            {
                Delete(directory);
            }

            foreach (var file in Directory.EnumerateFiles(Path))
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
            }
        }

        private static void Delete(string path)
        {
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
