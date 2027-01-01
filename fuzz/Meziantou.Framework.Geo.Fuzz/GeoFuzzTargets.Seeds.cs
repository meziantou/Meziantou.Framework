using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Geo.Fuzz;

public static partial class GeoFuzzTargets
{
    private static readonly string[] GeoJsonTexts =
    [
        """{"type":"Point","coordinates":[2.35,48.86,35]}""",
        """{"type":"Feature","id":42,"properties":{"name":"Paris","list":[1,2],"nested":{"a":null}},"geometry":{"type":"LineString","coordinates":[[0,0],[1,1]]}}""",
        """{"type":"FeatureCollection","name":"sample","features":[{"type":"Feature","geometry":{"type":"Polygon","coordinates":[[[0,0],[4,0],[4,4],[0,0]],[[1,1],[2,1],[2,2],[1,1]]]}},{"type":"Feature","geometry":{"type":"GeometryCollection","geometries":[{"type":"MultiPoint","coordinates":[[1,2]]},{"type":"MultiPolygon","coordinates":[[[[0,0],[1,0],[1,1],[0,0]]]]}]}},{"type":"Feature","geometry":null}]}""",
    ];

    private static readonly string[] PolylineTexts = ["_p~iF~ps|U_ulLnnqC_mqNvxq`@", "_izlhA~rlgdF_{geC~ywl@_kwzCn`{nI", "??", ""];

    private static IEnumerable<(string Name, byte[] Data)> GetGeoJsonSeeds()
    {
        for (var i = 0; i < GeoJsonTexts.Length; i++)
        {
            yield return FuzzSeed.FromText("inline-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), GeoJsonTexts[i]);
        }

        foreach (var (name, data) in GetTestFiles(".geojson"))
        {
            yield return (name, data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTopoJsonSeeds()
    {
        foreach (var (name, data) in GetTestFiles(".topojson"))
        {
            yield return (name, [0, .. data]);
            yield return (name + "-quantized", [100, .. data]);
        }

        // The rings round to one and two positions of a grid of 99 values, and one of them touches another polygon
        const string SmallRings = """{"type":"Topology","objects":{"a":{"type":"GeometryCollection","geometries":[{"type":"Polygon","arcs":[[0]]},{"type":"MultiPolygon","arcs":[[[1],[2]]]},{"type":"Point","coordinates":[98,98]}]}},"arcs":[[[0,0],[0.1,0],[0,0.1],[0,0]],[[0,0],[50,0],[50,50],[0,0]],[[20,10],[20.1,10],[21,10],[20,10]]]}""";
        yield return FuzzSeed.FromText("rings-smaller-than-the-grid", [1], SmallRings);
        yield return FuzzSeed.FromText("rings-smaller-than-the-grid-not-quantized", [0], SmallRings);
        yield return FuzzSeed.FromText("disconnected-arcs", [0], """{"type":"Topology","objects":{"a":{"type":"LineString","arcs":[0,-2]}},"arcs":[[[0,0],[1,0]],[[1,0],[6,0]]]}""");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWktSeeds()
    {
        var index = 0;
        foreach (var columns in GetWktTable())
        {
            yield return FuzzSeed.FromText("wkt-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), columns[0]);
            index++;
        }

        yield return FuzzSeed.FromText("ewkt", "SRID=4326;MULTIPOINT Z ((1 2 3), (4 5 6))");
        yield return FuzzSeed.FromText("empty", "GEOMETRYCOLLECTION (POINT EMPTY, POLYGON (EMPTY, (0 0, 1 0, 1 1, 0 0)))");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWkbSeeds()
    {
        var index = 0;
        foreach (var columns in GetWktTable())
        {
            // The legacy WKB of OGR is "-" for the geometries it cannot write
            foreach (var column in new[] { 1, 2, 3 }.Where(column => columns[column] is not "-"))
            {
                yield return ("wkb-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + column.ToString(System.Globalization.CultureInfo.InvariantCulture), Convert.FromHexString(columns[column]));
            }

            index++;
        }

        // EWKB with the Z flag and the SRID 4326, as PostGIS writes it
        yield return ("ewkb", Convert.FromHexString("01010000A0E6100000000000000000F03F00000000000000400000000000000840"));

        // Big-endian: a line, a polygon, and a multi-line-string of a little-endian line and a big-endian line
        yield return ("big-endian-line", Convert.FromHexString("0000000002000000023FF0000000000000400000000000000040080000000000004010000000000000"));
        yield return ("big-endian-polygon", Convert.FromHexString("0000000003000000010000000400000000000000000000000000000000401000000000000000000000000000004010000000000000401000000000000000000000000000000000000000000000"));
        yield return ("mixed-byte-orders", Convert.FromHexString("000000000500000002010200000002000000000000000000F03F00000000000000400000000000000840000000000000104000000000020000000240140000000000004018000000000000401C0000000000004020000000000000"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPolylineSeeds()
    {
        for (var i = 0; i < PolylineTexts.Length; i++)
        {
            yield return FuzzSeed.FromText("polyline-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), [i is 1 ? (byte)6 : (byte)5], PolylineTexts[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetKmlSeeds()
    {
        foreach (var (name, data) in GetTestFiles(".kml"))
        {
            yield return (name, [0, .. data]);
        }

        foreach (var (name, data) in GetTestFiles(".kmz"))
        {
            yield return (name, [1, .. data]);
        }

        yield return FuzzSeed.FromText("nested-elements", [0], $"<kml><Document><name>{string.Concat(Enumerable.Repeat("<a>", 600))}{string.Concat(Enumerable.Repeat("</a>", 600))}</name><Placemark/></Document></kml>");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGpxSeeds()
    {
        foreach (var (name, data) in GetTestFiles(".gpx"))
        {
            yield return (name, data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetShapefileSeeds()
    {
        var files = GetTestFiles("").ToList();
        foreach (var (name, shp) in files.Where(file => file.Name.EndsWith(".shp", StringComparison.OrdinalIgnoreCase)))
        {
            var dbf = files.FirstOrDefault(file => string.Equals(file.Name, name[..^4] + ".dbf", StringComparison.OrdinalIgnoreCase)).Data ?? [];
            byte[] length = [(byte)shp.Length, (byte)(shp.Length >> 8)];
            yield return (name, [1, .. length, .. shp, .. dbf]);
            yield return (name + "-zip", [3, .. length, .. shp, .. dbf]);
            yield return (name + "-nodbf", [0, .. length, .. shp]);
        }

        // Two rings with enough positions to be searched by blocks, one with a hole, and a ring around both
        List<(double X, double Y)[]> rings =
        [
            Circle(0, 0, 10, 80, isClockwise: true),
            Circle(1, 1, 2, 20, isClockwise: false),
            Circle(30, 0, 10, 40, isClockwise: true),
            Circle(15, 0, 60, 100, isClockwise: true),
        ];
        var polygon = CreatePolygonShapefile(rings);
        yield return ("rings-with-many-positions", [0, (byte)polygon.Length, (byte)(polygon.Length >> 8), .. polygon]);

        static (double X, double Y)[] Circle(double x, double y, double radius, int count, bool isClockwise)
        {
            var positions = new (double X, double Y)[count + 1];
            for (var i = 0; i < positions.Length; i++)
            {
                var angle = Math.Tau * (i % count) / count * (isClockwise ? -1 : 1);
                positions[i] = (x + (radius * Math.Cos(angle)), y + (radius * Math.Sin(angle)));
            }

            return positions;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetShapefileNumberSeeds()
    {
        string[] numbers = ["9007199254740993", "18446744073709551615", "18446744073709551616", "-9223372036854775808", "-1", "1.0", "1e3", "1.5", "-0.0", "0.999999999999999999", "0.12345678901234567890123456", "1e-30", "1.2345e-27", "1e300", "1e400"];
        foreach (var number in numbers)
        {
            yield return FuzzSeed.FromText("json-" + number, [0], number);
            yield return FuzzSeed.FromText("decimal-" + number, [1], number);
        }
    }

    // A file of a single polygon record. The boxes, which the reader does not use, are empty.
    private static byte[] CreatePolygonShapefile(List<(double X, double Y)[]> rings)
    {
        const int PolygonType = 5;
        var positionCount = rings.Sum(ring => ring.Length);
        var contentLength = 44 + (4 * rings.Count) + (16 * positionCount);
        var file = new byte[100 + 8 + contentLength];
        BinaryPrimitives.WriteInt32BigEndian(file, 9994);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(24), file.Length / 2);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), 1000);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(32), PolygonType);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(100), 1);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(104), contentLength / 2);

        var content = file.AsSpan(108);
        BinaryPrimitives.WriteInt32LittleEndian(content, PolygonType);
        BinaryPrimitives.WriteInt32LittleEndian(content[36..], rings.Count);
        BinaryPrimitives.WriteInt32LittleEndian(content[40..], positionCount);
        var partOffset = 44;
        var positionOffset = 44 + (4 * rings.Count);
        var start = 0;
        foreach (var ring in rings)
        {
            BinaryPrimitives.WriteInt32LittleEndian(content[partOffset..], start);
            partOffset += 4;
            start += ring.Length;
            foreach (var (x, y) in ring)
            {
                BinaryPrimitives.WriteDoubleLittleEndian(content[positionOffset..], x);
                BinaryPrimitives.WriteDoubleLittleEndian(content[(positionOffset + 8)..], y);
                positionOffset += 16;
            }
        }

        return file;
    }

    private static IEnumerable<string[]> GetWktTable()
    {
        var (_, data) = GetTestFiles(".tsv").Single();
        foreach (var line in Encoding.UTF8.GetString(data).Split('\n'))
        {
            if (line.Length is 0 || line[0] is '#')
                continue;

            yield return line.TrimEnd('\r').Split('\t');
        }
    }

    // The files of tests/Meziantou.Framework.Geo.Tests/TestData with an extension, named "<folder>-<file>"
    private static IEnumerable<(string Name, byte[] Data)> GetTestFiles(string extension)
    {
        var assembly = typeof(GeoFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(TestDataPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var name = resourceName[TestDataPrefix.Length..].Replace('\\', '/');
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                continue;

            using var stream = FuzzResources.Open(assembly, resourceName);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name.Replace('/', '-'), memory.ToArray());
        }
    }
}
