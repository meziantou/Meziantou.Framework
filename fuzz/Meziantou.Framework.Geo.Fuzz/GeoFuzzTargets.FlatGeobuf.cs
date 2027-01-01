using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Geo.Fuzz;

public static partial class GeoFuzzTargets
{
    /// <summary>
    /// <c>options, west, south, east, north, data</c>: the four signed bytes are a box in degrees, used for a bounded read
    /// when bit 0 of <c>options</c> is set. Bit 1 writes without a spatial index, and <c>options &gt;&gt; 2</c> sets the
    /// size of the nodes of the index (2 + value). The features read are written back, and the writer is stable: reading
    /// what it wrote and writing it again gives the same bytes. A bounded read of the output gives the features whose bounds
    /// intersect the box, as a read of the whole output does once filtered. A box of an odd width is turned inside out: it
    /// then crosses the 180th meridian.
    /// </summary>
    [FuzzTarget("geo-flatgeobuf", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetFlatGeobufSeeds))]
    [FuzzDictionary(nameof(FlatGeobufTokens))]
    internal static void FlatGeobufTarget(byte options, ReadOnlySpan<byte> data)
    {
        var box = ReadSearchBox(ref data);
        var bytes = data.ToArray();
        var features = Read(() => FlatGeobuf.Read(bytes));
        var bounded = (options & 1) is 0 ? null : Read(() => FlatGeobuf.Read(bytes, new FlatGeobufReaderOptions { Bounds = box }));
        if (features is null)
            return;

        FuzzAssert.Equal(Describe(features), Describe(Read(() => FlatGeobuf.Read(new MemoryStream(bytes, writable: false)))), "Reading the data from a stream gives other features than reading it from memory");
        Exercise(features);
        if (bounded is not null)
        {
            Exercise(bounded);
        }

        if (!IsFinite(features))
            return;

        var writerOptions = new FlatGeobufWriterOptions { IncludeSpatialIndex = (options & 2) is 0, IndexNodeSize = (ushort)(2 + (options >> 2)) };
        var first = FlatGeobuf.Write(features, writerOptions);
        var reread = FlatGeobuf.Read(first);
        FuzzAssert.Equal(features.Count, reread.Count, "The FlatGeobuf written does not have a feature per feature read");
        Exercise(reread);
        var second = FlatGeobuf.Write(reread, writerOptions);
        FuzzAssert.Equal(Convert.ToHexString(first), Convert.ToHexString(second), "Writing the FlatGeobuf read from the output of the writer gives another FlatGeobuf");

        // The index and the scan of the features select the same features, in any order
        var expected = reread.Where(feature => feature.Geometry?.GetBounds() is { } bounds && box.Intersects(bounds)).Select(Describe).Order(StringComparer.Ordinal);
        var actual = FlatGeobuf.Read(first, new FlatGeobufReaderOptions { Bounds = box }).Select(Describe).Order(StringComparer.Ordinal);
        FuzzAssert.Equal(string.Join('\n', expected), string.Join('\n', actual), "A bounded read does not give the features that intersect the box");
    }

    /// <summary>
    /// <c>(type, value (8 bytes, little-endian))*</c>: the integers that a property has in the features. They are read back
    /// equal when a <see cref="long"/> or a <see cref="ulong"/> holds them all, and as the nearest doubles otherwise.
    /// </summary>
    [FuzzTarget("geo-flatgeobuf-integers", MaxLength = 9 * 64)]
    [FuzzSeedSource(nameof(GetFlatGeobufIntegersSeeds))]
    internal static void FlatGeobufIntegersTarget(ReadOnlySpan<byte> data)
    {
        var features = new GeoFeatureCollection();
        var values = new List<Int128>();
        while (data.Length >= 9)
        {
            var bits = BinaryPrimitives.ReadInt64LittleEndian(data[1..]);
            object value = (data[0] % 8) switch
            {
                0 => (sbyte)bits,
                1 => (byte)bits,
                2 => (short)bits,
                3 => (ushort)bits,
                4 => (int)bits,
                5 => (uint)bits,
                6 => bits,
                _ => (ulong)bits,
            };
            values.Add(value is ulong unsigned ? unsigned : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
            features.Add(new GeoFeature(geometry: null, new Dictionary<string, object?>(StringComparer.Ordinal) { ["n"] = value }));
            data = data[9..];
        }

        var reread = FlatGeobuf.Read(FlatGeobuf.Write(features));
        FuzzAssert.Equal(features.Count, reread.Count, "The FlatGeobuf written does not have a feature per feature");
        if (features.Count is 0)
            return;

        var min = values.Min();
        var isInteger = values.Max() <= (min < 0 ? long.MaxValue : ulong.MaxValue);
        for (var i = 0; i < values.Count; i++)
        {
            var actual = reread[i].Properties["n"];
            FuzzAssert.Equal(isInteger, actual is not double, "The column is not an integer one exactly when an integer type holds all its values");
            if (actual is double number)
            {
                FuzzAssert.True(number == (double)values[i], $"The integer {values[i]} is read back as {number}");
            }
            else
            {
                FuzzAssert.True(Convert.ToString(actual, System.Globalization.CultureInfo.InvariantCulture) == values[i].ToString(System.Globalization.CultureInfo.InvariantCulture), $"The integer {values[i]} is read back as {actual}");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFlatGeobufIntegersSeeds()
    {
        yield return ("long-and-ulong", [.. Value(7, 9007199254740993), .. Value(6, 1)]);
        yield return ("ulong-above-long", [.. Value(4, 1), .. Value(7, -1), .. Value(1, 2)]);
        yield return ("ulong-above-long-and-negative", [.. Value(7, -1), .. Value(4, -1)]);
        yield return ("ulong", [.. Value(7, -1), .. Value(7, 1)]);
        yield return ("small-types", [.. Value(0, -1), .. Value(1, 255), .. Value(2, -2), .. Value(3, 65535), .. Value(5, uint.MaxValue)]);

        static byte[] Value(byte type, long value)
        {
            var result = new byte[9];
            result[0] = type;
            BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(1), value);
            return result;
        }
    }

    private static GeoBounds ReadBox(ref ReadOnlySpan<byte> data)
    {
        var a = (sbyte)FuzzReader.ReadByte(ref data);
        var b = (sbyte)FuzzReader.ReadByte(ref data);
        var c = (sbyte)FuzzReader.ReadByte(ref data);
        var d = (sbyte)FuzzReader.ReadByte(ref data);
        return new GeoBounds(Math.Min(a, c), Math.Min(b, d), Math.Max(a, c), Math.Max(b, d));
    }

    private static GeoBounds ReadSearchBox(ref ReadOnlySpan<byte> data)
    {
        var box = ReadBox(ref data);
        return ((int)(box.East - box.West) & 1) is 1 ? box with { West = box.East, East = box.West } : box;
    }

    private static string Describe(GeoFeature feature)
    {
        var collection = new GeoFeatureCollection { feature };
        return Describe(collection);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFlatGeobufSeeds()
    {
        foreach (var (name, data) in GetTestFiles(".fgb"))
        {
            yield return (name, [0, 0x80, 0x80, 0x7F, 0x7F, .. data]);
            yield return (name + "-bounded", [1, 0xF6, 0xF6, 10, 10, .. data]);
            yield return (name + "-noindex", [3 | (6 << 2), 0, 0, 40, 40, .. data]);
        }
    }
}
