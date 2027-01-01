using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Geo.Fuzz;

public static partial class GeoFuzzTargets
{
    private const string Wgs84Wkt = """GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563]],PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]]""";

    private static readonly string[] CoordinateSystemTokens =
    [
        "PROJCS[", "GEOGCS[", "COMPD_CS[", "GEOCCS[", "VERT_CS[", "PROJCRS[", "DATUM[", "SPHEROID[", "PRIMEM[", "UNIT[", "PROJECTION[", "PARAMETER[", "AXIS[", "TOWGS84[", "AUTHORITY[", "EXTENSION[", "ID[", "\"EPSG\"", "\"PROJ4\"", "+nadgrids=@null",
        "EAST", "NORTH", "SOUTH", "WEST", "\"degree\"", "\"grad\"", "\"metre\"", "\"US survey foot\"", "0.0174532925199433", "0.3048006096012192", "6378137", "298.257223563", "NaN", "1e308", "-", "0", "90", "[", "]", "(", ")", ",", "\"",
        "\"Transverse_Mercator\"", "\"Gauss_Kruger\"", "\"Lambert_Conformal_Conic\"", "\"Lambert_Conformal_Conic_1SP\"", "\"Lambert_Conformal_Conic_2SP\"", "\"Mercator\"", "\"Mercator_1SP\"", "\"Mercator_2SP\"", "\"Mercator_Auxiliary_Sphere\"",
        "\"central_meridian\"", "\"longitude_of_center\"", "\"latitude_of_origin\"", "\"standard_parallel_1\"", "\"standard_parallel_2\"", "\"scale_factor\"", "\"false_easting\"", "\"false_northing\"", "\"azimuth\"", "\"Auxiliary_Sphere_Type\"",
    ];

    // Web Mercator, Lambert-93, NTF (a shift of datum, and grads from Paris), the UTM zones next to the 180th meridian, and the
    // geographic system of NTF
    private static readonly CoordinateReferenceSystem[] CoordinateSystems =
    [
        CoordinateReferenceSystem.Wgs84,
        CoordinateReferenceSystem.WebMercator,
        CoordinateReferenceSystem.Lambert93,
        CoordinateReferenceSystem.FromEpsg(27572)!,
        CoordinateReferenceSystem.FromEpsg(27700)!,
        CoordinateReferenceSystem.Utm(1, isNorthernHemisphere: true),
        CoordinateReferenceSystem.Utm(60, isNorthernHemisphere: false),
        ((ProjectedCoordinateSystem)CoordinateReferenceSystem.FromEpsg(27572)!).GeographicCoordinateSystem,
    ];

    /// <summary>
    /// <c>longitude, latitude, text</c>: the text is the definition of a coordinate system. An invalid one is rejected with
    /// a <see cref="FormatException"/>, or a <see cref="NotSupportedException"/>. Any other one converts the position, two
    /// signed bytes in degrees, in both directions without an exception, to a longitude and a latitude of the globe.
    /// </summary>
    [FuzzTarget("geo-crs-wkt")]
    [FuzzSeedSource(nameof(GetCoordinateSystemSeeds))]
    [FuzzDictionary(nameof(CoordinateSystemTokens))]
    internal static void CoordinateSystemWktTarget(byte longitude, byte latitude, string text)
    {
        CoordinateReferenceSystem system;
        try
        {
            system = CoordinateReferenceSystem.ParseWkt(text);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            return;
        }

        var position = new GeoPosition((sbyte)longitude, Math.Clamp((int)(sbyte)latitude, -90, 90));
        var projected = system.FromWgs84(position);
        var back = system.ToWgs84(projected);

        // A position can be out of the domain of a projection, such as the other side of the Earth of a transverse Mercator
        if (double.IsFinite(back.Longitude) && double.IsFinite(back.Latitude))
        {
            FuzzAssert.True(Math.Abs(back.Longitude) <= 180 && Math.Abs(back.Latitude) <= 90, $"The position {Describe(position)} is converted to {Describe(projected)}, then to {Describe(back)}, which is outside of the globe");
        }

        // The same text gives the same system
        FuzzAssert.Equal(Describe(projected), Describe(CoordinateReferenceSystem.ParseWkt(text).FromWgs84(position)), "Parsing the definition again gives another coordinate system");
    }

    /// <summary>
    /// <c>system, positions</c>: pairs of signed bytes, the longitudes times 1.5 so that many are ±180. A ring converted to a
    /// coordinate system and back has the same vertices, with the same side of the 180th meridian. The systems that only
    /// cover a region are given the positions of this region.
    /// </summary>
    [FuzzTarget("geo-crs-transform")]
    [FuzzSeedSource(nameof(GetCoordinateSystemTransformSeeds))]
    internal static void CoordinateSystemTransformTarget(byte systemIndex, ReadOnlySpan<byte> data)
    {
        var index = systemIndex % CoordinateSystems.Length;
        var system = CoordinateSystems[index];
        while (data.Length >= 2)
        {
            var (x, y) = ((sbyte)data[0], (sbyte)data[1]);
            data = data[2..];
            var position = index switch
            {
                0 or 1 => new GeoPosition(Math.Clamp(x * 1.5, -180, 180), Math.Clamp((int)y, -85, 85)),
                2 or 3 or 7 => new GeoPosition(3 + (x / 20.0), 46.5 + (y / 30.0)),
                4 => new GeoPosition(-2 + (x / 40.0), 54 + (y / 30.0)),
                5 => new GeoPosition(-177 + (x * 3 / 128.0), Math.Abs((int)y) / 1.6),
                _ => new GeoPosition(177 + (x * 3 / 128.0), -Math.Abs((int)y) / 1.6),
            };

            // The shifts of datum are accurate to a few centimeters both ways
            var tolerance = index is 3 or 4 or 7 ? 1e-6 : 1e-8;
            var back = system.ToWgs84(system.FromWgs84(position));
            FuzzAssert.True(Math.Abs(back.Longitude - position.Longitude) <= tolerance && Math.Abs(back.Latitude - position.Latitude) <= tolerance, $"{system}: the position {Describe(position)} becomes {Describe(back)}");
        }
    }

    /// <summary>
    /// <c>a, b</c>: two boxes, that can cross the 180th meridian. Their union contains their corners, does not depend on their
    /// order, and the union of a box with itself is the box. Two boxes intersect exactly when a corner or a side of one is
    /// in the other.
    /// </summary>
    [FuzzTarget("geo-bounds")]
    [FuzzSeedSource(nameof(GetBoundsSeeds))]
    internal static void BoundsTarget(ReadOnlySpan<byte> data)
    {
        var a = ReadGlobeBox(ref data);
        var b = ReadGlobeBox(ref data);
        var union = a.Union(b);
        foreach (var box in new[] { a, b })
        {
            FuzzAssert.Equal(box, box.Union(box), "The union of a box with itself is another box");
            FuzzAssert.True(box.Intersects(box), $"The box {box} does not intersect itself");
            foreach (var corner in new GeoPosition[] { new(box.West, box.South), new(box.West, box.North), new(box.East, box.South), new(box.East, box.North) })
            {
                FuzzAssert.True(box.Contains(corner), $"The box {box} does not contain its corner {Describe(corner)}");
                FuzzAssert.True(union.Contains(corner), $"The union {union} of {a} and {b} does not contain the corner {Describe(corner)}");
            }
        }

        FuzzAssert.Equal(a.Intersects(b), b.Intersects(a), $"The intersection of {a} and {b} depends on their order");

        // The boxes have whole coordinates: every position they share can be moved to one
        var intersects = false;
        for (var longitude = -180; longitude <= 180 && !intersects; longitude++)
        {
            var latitude = Math.Max(a.South, b.South);
            intersects = a.Contains(new GeoPosition(longitude, latitude)) && b.Contains(new GeoPosition(longitude, latitude));
        }

        FuzzAssert.Equal(intersects, a.Intersects(b), $"Intersects is not whether {a} and {b} have a position in common");
    }

    private static GeoBounds ReadGlobeBox(ref ReadOnlySpan<byte> data)
    {
        // A west side that is east of the east side: the box crosses the 180th meridian
        var west = Math.Clamp((sbyte)FuzzReader.ReadByte(ref data) * 2, -180, 180);
        var south = Math.Clamp((int)(sbyte)FuzzReader.ReadByte(ref data), -90, 90);
        var east = Math.Clamp((sbyte)FuzzReader.ReadByte(ref data) * 2, -180, 180);
        var north = Math.Clamp((int)(sbyte)FuzzReader.ReadByte(ref data), -90, 90);
        return new GeoBounds(west, Math.Min(south, north), east, Math.Max(south, north));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCoordinateSystemSeeds()
    {
        foreach (var (name, data) in GetTestFiles(".prj"))
        {
            yield return (name, [3, 47, .. data]);
        }

        (string Name, string Text)[] definitions =
        [
            ("geographic", Wgs84Wkt),
            ("lambert-93-esri", """PROJCS["RGF_1993_Lambert_93",GEOGCS["GCS_RGF_1993",DATUM["D_RGF_1993",SPHEROID["GRS_1980",6378137.0,298.257222101]],PRIMEM["Greenwich",0.0],UNIT["Degree",0.0174532925199433]],PROJECTION["Lambert_Conformal_Conic"],PARAMETER["False_Easting",700000.0],PARAMETER["False_Northing",6600000.0],PARAMETER["Central_Meridian",3.0],PARAMETER["Standard_Parallel_1",44.0],PARAMETER["Standard_Parallel_2",49.0],PARAMETER["Latitude_Of_Origin",46.5],UNIT["Meter",1.0]]"""),
            ("ntf-paris-grads", """PROJCS["NTF_Paris_Lambert_Zone_II",GEOGCS["GCS_NTF_Paris",DATUM["D_NTF",SPHEROID["Clarke_1880_IGN",6378249.2,293.466021293627]],PRIMEM["Paris",2.33722917],UNIT["Grad",0.0157079632679489]],PROJECTION["Lambert_Conformal_Conic"],PARAMETER["False_Easting",600000],PARAMETER["False_Northing",2200000],PARAMETER["Central_Meridian",0],PARAMETER["Standard_Parallel_1",52],PARAMETER["Scale_Factor",0.99987742],PARAMETER["Latitude_Of_Origin",52],UNIT["Meter",1]]"""),
            ("utm", $"""PROJCS["UTM zone 31N",{Wgs84Wkt},PROJECTION["Transverse_Mercator"],PARAMETER["latitude_of_origin",0],PARAMETER["central_meridian",3],PARAMETER["scale_factor",0.9996],PARAMETER["false_easting",500000],PARAMETER["false_northing",0],UNIT["metre",1],AXIS["Easting",EAST],AXIS["Northing",NORTH]]"""),
            ("epsg-code", $"""PROJCS["Lambert-93",{Wgs84Wkt},UNIT["metre",1],AUTHORITY["EPSG","2154"]]"""),
            ("web-mercator-null-grid", """PROJCS["Mercator",GEOGCS["Popular",DATUM["Popular",SPHEROID["Sphere",6378137,0],TOWGS84[1,2,3,0,0,0,0],EXTENSION["PROJ4_GRIDS","@null"]],PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]],PROJECTION["Mercator_1SP"],PARAMETER["central_meridian",0],PARAMETER["scale_factor",1],UNIT["metre",1],EXTENSION["PROJ4","+proj=merc +nadgrids=@null"]]"""),
            ("mercator-2sp", $"""PROJCS["x",{Wgs84Wkt},PROJECTION["Mercator_2SP"],PARAMETER["standard_parallel_1",42],PARAMETER["central_meridian",51],UNIT["US survey foot",0.3048006096012192]]"""),
            ("south-axis", $"""PROJCS["x",{Wgs84Wkt},PROJECTION["Transverse_Mercator"],UNIT["metre",1],AXIS["Westing",WEST],AXIS["Southing",SOUTH]]"""),
            ("compound", $"""COMPD_CS["x + height",PROJCS["x",{Wgs84Wkt},PROJECTION["Mercator_Auxiliary_Sphere"],PARAMETER["Auxiliary_Sphere_Type",0],UNIT["metre",1]],VERT_CS["height",VERT_DATUM["d",2005],UNIT["metre",1]]]"""),
            ("helmert", """GEOGCS["BD72",DATUM["Reseau_National_Belge_1972",SPHEROID["International 1924",6378388,297],TOWGS84[-106.8686,52.2978,-103.7239,0.3366,-0.457,1.8422,-1.2747]],PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]]"""),
            ("wkt2", """PROJCRS["RGF93 v1 / Lambert-93",BASEGEOGCRS["RGF93 v1"],ID["EPSG",2154]]"""),
        ];
        foreach (var (name, text) in definitions)
        {
            yield return FuzzSeed.FromText(name, [3, 47], text);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCoordinateSystemTransformSeeds()
    {
        for (var i = 0; i < CoordinateSystems.Length; i++)
        {
            // 0x88 (-120) and 120 are the longitudes ±180
            yield return ("system-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), [(byte)i, 0x88, 10, 120, 10, 120, 0xF6, 0x88, 0xF6, 0, 0, 1, 2, 0x7F, 0x80]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBoundsSeeds()
    {
        yield return ("crossing-and-not", [85, 0, 0xAB, 10, 0, 0, 20, 10]);
        yield return ("both-crossing", [85, 0, 0xAB, 10, 80, 5, 0xB0, 20]);
        yield return ("complementary", [50, 0, 0xCE, 10, 0xCE, 0, 50, 10]);
        yield return ("whole-globe", [0xA6, 0xA6, 90, 90, 10, 0, 20, 10]);
        yield return ("sides-at-180", [80, 0, 90, 10, 0xA6, 0, 0xB0, 10]);
    }
}
