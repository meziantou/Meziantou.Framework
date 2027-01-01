using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Geo.Tests;

/// <summary>
/// Builds GeoParquet files whose pages are given byte by byte, for what pyarrow does not write: a column chunk is one data
/// page (version 1), or the data pages of <see cref="Column.Pages"/>, after a dictionary page when there is one.
/// </summary>
internal sealed class ParquetFileBuilder
{
    public const int Boolean = 0;
    public const int Int32 = 1;
    public const int Int64 = 2;
    public const int Float = 4;
    public const int Double = 5;
    public const int ByteArray = 6;
    public const int FixedLenByteArray = 7;

    public const string Geo = """{"version":"1.1.0","primary_column":"geometry","columns":{"geometry":{"encoding":"WKB","geometry_types":[]}}}""";
    public const string GeoWithCovering = """{"version":"1.1.0","primary_column":"geometry","columns":{"geometry":{"encoding":"WKB","geometry_types":[],"covering":{"bbox":{"xmin":["bbox","xmin"],"ymin":["bbox","ymin"],"xmax":["bbox","xmax"],"ymax":["bbox","ymax"]}}}}}""";
    public const string GeoWithTwoGeometries = """{"version":"1.1.0","primary_column":"geometry","columns":{"geometry":{"encoding":"WKB","geometry_types":[]},"other_geometry":{"encoding":"WKB","geometry_types":[]}}}""";

    private readonly List<byte> _file = [.. "PAR1"u8];
    private readonly string _geo;
    private readonly List<byte[]> _rowGroups = [];
    private Column[] _columns = [];
    private long _rowCount;
    private (long Start, long Length) _previousChunk;

    public ParquetFileBuilder(string geo)
    {
        _geo = geo;
    }

    // The values of LogicalType: FLOAT16 (15), and TIMESTAMP (8) of nanoseconds adjusted to UTC
    public static byte[] Float16Type => [0xFC, 0x00, 0x00];

    public static byte[] TimestampNanosUtcType => [0x8C, 0x11, 0x1C, 0x3C, 0x00, 0x00, 0x00, 0x00];

    // TIME (7) of microseconds or nanoseconds, not adjusted to UTC
    public static byte[] TimeMicrosType => [0x7C, 0x12, 0x1C, 0x2C, 0x00, 0x00, 0x00, 0x00];

    public static byte[] TimeNanosType => [0x7C, 0x12, 0x1C, 0x3C, 0x00, 0x00, 0x00, 0x00];

    /// <summary>The compression codecs that the reader supports: none, Snappy, GZIP, Brotli, LZ4 (Hadoop), Zstandard and LZ4_RAW.</summary>
    public static int[] Codecs => [0, 1, 2, 4, 5, 6, 7];

    // The value of LogicalType: DECIMAL (5), with its scale and its precision
    public static byte[] DecimalType(int scale, int precision) => new ThriftStruct().AddStruct(5, new ThriftStruct().AddInt32(1, scale).AddInt32(2, precision).ToArray()).ToArray();

    /// <summary>The files that the unit tests read.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetSamples()
    {
        yield return ("two-geometries", TwoGeometries());
        yield return ("float16", Float16([0x3800, 0xC100, 0x0000, 0x8000, 0x7C00, 0xFC00, 0x7E00]));
        yield return ("timestamp-nanos", TimestampNanos([-101, -100, -99, -1, 0, 1, 99, 100]));
        yield return ("zero-bit-dictionary", ZeroBitDictionary());
        yield return ("lz4-hadoop-chunks", Lz4HadoopChunks());
        yield return ("antimeridian-statistics", Antimeridian(withStatistics: true));
        yield return ("antimeridian-no-statistics", Antimeridian(withStatistics: false));
        yield return ("nullable-pages", NullablePages().File);
        yield return ("uncompressed-page-of-compressed-column", UncompressedPageOfCompressedColumn());
        yield return ("not-finite-points", NotFinitePoints());
        yield return ("null-rows", NullRows(1_000_000_000));
        yield return ("missing-rows", MissingRows(int.MaxValue));
        yield return ("wide-byte-stream-split-nulls", WideByteStreamSplitNulls());
        yield return ("large-dictionary-value", LargeDictionaryValue(valueLength: 200_000, rowCount: 20_000));
        yield return ("large-dictionary-geometry", LargeDictionaryGeometry(pointCount: 1_000, rowCount: 20_000));
        yield return ("boolean-dictionary", BooleanDictionary(length: 100));
        yield return ("large-delta-prefix", LargeDeltaPrefix(valueLength: 100_000, rowCount: 4_000));
        yield return ("overlapping-column-chunks", OverlappingColumnChunks());
        yield return ("encrypted-column", EncryptedColumn(hasMetadata: true));
        yield return ("covering-double", AntimeridianHiddenByOtherRows(isFloat: false, withStatistics: true));
        yield return ("covering-float", AntimeridianHiddenByOtherRows(isFloat: true, withStatistics: true));
        yield return ("spherical-edges", SphericalEdges(withStatistics: true));
        yield return ("unknown-edges", new ParquetFileBuilder(WithEdges(Geo, "geodesic")).AddRowGroup(1, Geometry(Point(1, 2))).Build());
        foreach (var codec in Codecs)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"null-page-codec-{codec}"), NullPage(codec));
        }
    }

    public static byte[] TwoGeometries() => new ParquetFileBuilder(GeoWithTwoGeometries)
        .AddRowGroup(1, Geometry(Point(1, 2)), Geometry(Point(3, 4)) with { Path = "other_geometry" }, new Column("value", Int32, [42, 0, 0, 0]))
        .Build();

    public static byte[] Float16(ushort[] values)
    {
        var page = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(i * 2), values[i]);
        }

        return WithValues(values.Length, new Column("value", FixedLenByteArray, page) { TypeLength = 2, LogicalType = Float16Type });
    }

    public static byte[] TimestampNanos(long[] values)
    {
        var page = new byte[values.Length * 8];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(i * 8), values[i]);
        }

        return WithValues(values.Length, new Column("value", Int64, page) { LogicalType = TimestampNanosUtcType });
    }

    /// <summary>The dictionary has one entry, 42; the indexes have a bit width of 0, and are one group of 8 bit-packed values.</summary>
    public static byte[] ZeroBitDictionary() => WithValues(8, new Column("value", Int32, [0x00, 0x03]) { Dictionary = [42, 0, 0, 0], DictionaryCount = 1, Encoding = 8 });

    /// <summary>The values "ABCD" and "EFGH": the page is a Hadoop LZ4 block of 2 chunks, then a block of 1 chunk, then an empty block.</summary>
    public static byte[] Lz4HadoopChunks() => WithValues(2, new Column("value", FixedLenByteArray,
        [0, 0, 0, 6, 0, 0, 0, 4, 0x30, .. "ABC"u8, 0, 0, 0, 4, 0x30, .. "DEF"u8, 0, 0, 0, 2, 0, 0, 0, 3, 0x20, .. "GH"u8, 0, 0, 0, 0])
    { TypeLength = 4, Codec = 5, UncompressedLength = 8 });

    /// <summary>
    /// A nullable column of INT32 values: pages of versions 1 and 2 whose nulls are at the start, in the middle, at the end,
    /// everywhere and nowhere. The geometry column is required.
    /// </summary>
    public static (byte[] File, int?[] Values) NullablePages()
    {
        int?[][] pages = [[null, null, 1, 2, 3], [4, null, 5, null, null, 6, 7, 8, null], [9, 10, null], [null, null, null], [11, 12], [null, 13, null], [14, null, 15]];
        var column = new Column("value", Int32, [])
        {
            IsNullable = true,
            Pages = [.. pages.SelectMany(page => new[] { CreatePage(page, isVersion2: false), CreatePage(page, isVersion2: true) })],
        };

        int?[] expected = [.. pages.SelectMany(page => page.Concat(page))];
        return (WithValues(expected.Length, column), expected);

        static DataPage CreatePage(int?[] values, bool isVersion2)
        {
            // A group of 8 bit-packed definition levels is a byte: 1 for a value, 0 for null
            var levels = new byte[1 + ((values.Length + 7) / 8)];
            levels[0] = (byte)(((levels.Length - 1) << 1) | 1);
            var data = new List<byte>();
            for (var i = 0; i < values.Length; i++)
            {
                if (values[i] is { } value)
                {
                    levels[1 + (i / 8)] |= (byte)(1 << (i % 8));
                    data.AddRange(Int32Bytes(value));
                }
            }

            return isVersion2
                ? new DataPage(values.Length, [.. levels, .. data]) { IsVersion2 = true, DefinitionLevelsLength = levels.Length }
                : new DataPage(values.Length, [.. Int32Bytes(levels.Length), .. levels, .. data]);
        }
    }

    /// <summary>The values 1 to 4 of a Snappy column: a compressed page, then a page of version 2 that is not compressed.</summary>
    public static byte[] UncompressedPageOfCompressedColumn() => WithValues(4, new Column("value", Int32, [])
    {
        Codec = 1,
        Pages =
        [
            // Snappy: the length (8), then a literal of 8 bytes
            new DataPage(2, [8, 7 << 2, 1, 0, 0, 0, 2, 0, 0, 0]) { UncompressedLength = 8 },
            new DataPage(2, [3, 0, 0, 0, 4, 0, 0, 0]) { IsVersion2 = true, IsCompressed = false },
        ],
    });

    /// <summary>Points with NaN or infinite coordinates, which are no geometry, then POINT (1 2), and a line with one finite position.</summary>
    public static byte[] NotFinitePoints()
    {
        byte[][] geometries =
        [
            Point(double.NaN, double.NaN),
            Point(double.NaN, 2),
            Point(1, double.NaN),
            Point(double.PositiveInfinity, 2),
            Point(1, double.NegativeInfinity),
            Point(1, 2),
            [1, 2, 0, 0, 0, 2, 0, 0, 0, .. DoubleBytes(double.NaN), .. DoubleBytes(0), .. DoubleBytes(3), .. DoubleBytes(4)],
        ];
        return new ParquetFileBuilder(Geo).AddRowGroup(geometries.Length, Geometry(geometries)).Build();
    }

    /// <summary>
    /// Row groups in the middle of the map, at its east side, at its west side, and across the antimeridian: the bbox of
    /// the last one has its xmin greater than its xmax. With statistics, the first one can be skipped, and its geometry is
    /// not valid.
    /// </summary>
    public static byte[] Antimeridian(bool withStatistics)
    {
        var builder = new ParquetFileBuilder(GeoWithCovering);
        Add(0, Point(0, 0), 0, 0);
        Add(1, Point(172, 0), 172, 172);
        Add(2, Point(-172, 0), -172, -172);
        Add(3, [1, 4, 0, 0, 0, 2, 0, 0, 0, .. Point(178, 0), .. Point(-178, 0)], 178, -178);
        return builder.Build();

        void Add(byte id, byte[] wkb, double xmin, double xmax)
        {
            if (withStatistics && id is 0)
            {
                wkb = [0xFF];
            }

            builder.AddRowGroup(1, new Column("id", Int32, [id, 0, 0, 0]), Geometry(wkb), Bbox("xmin", xmin), Bbox("ymin", 0), Bbox("xmax", xmax), Bbox("ymax", 0));
        }

        Column Bbox(string name, double value)
        {
            var bytes = DoubleBytes(value);
            return new Column("bbox." + name, Double, bytes) { Min = withStatistics ? bytes : null, Max = withStatistics ? bytes : null };
        }
    }

    /// <summary>Rows without a geometry and without a value: the definition levels of both columns are one run.</summary>
    public static byte[] NullRows(int rowCount)
    {
        byte[] levels = [.. Varint((ulong)rowCount << 1), 0];
        byte[] page = [.. Int32Bytes(levels.Length), .. levels];
        return new ParquetFileBuilder(Geo)
            .AddRowGroup(rowCount, new Column("geometry", ByteArray, page) { IsNullable = true }, new Column("value", Int32, page) { IsNullable = true })
            .Build();
    }

    /// <summary>A row group that declares many rows, whose only page has one.</summary>
    public static byte[] MissingRows(int rowCount) => new ParquetFileBuilder(Geo)
        .AddRowGroup(rowCount, Geometry() with { Pages = [new DataPage(1, Geometry(Point(1, 2)).Page)] })
        .Build();

    /// <summary>A nullable column of values of 1 GB, with the BYTE_STREAM_SPLIT encoding, that only has nulls.</summary>
    public static byte[] WideByteStreamSplitNulls() => WithValues(3, new Column("value", FixedLenByteArray, [.. Int32Bytes(2), 3 << 1, 0]) { TypeLength = 1_000_000_000, Encoding = 9, IsNullable = true });

    /// <summary>A column of bytes, whose rows are all the same value of a dictionary.</summary>
    public static byte[] LargeDictionaryValue(int valueLength, int rowCount)
    {
        // The dictionary index 0, of a bit width of 1
        byte[] indexes = [1, .. Varint((ulong)rowCount << 1), 0];
        return new ParquetFileBuilder(Geo)
            .AddRowGroup(rowCount,
                Geometry() with { Page = indexes, Dictionary = Geometry(Point(1, 2)).Page, DictionaryCount = 1, Encoding = 8 },
                new Column("value", ByteArray, indexes) { Dictionary = [.. Int32Bytes(valueLength), .. new byte[valueLength]], DictionaryCount = 1, Encoding = 8 })
            .Build();
    }

    /// <summary>A column of lines, whose rows are all the same value of a dictionary: its points go from (0, 0) to (1, 1).</summary>
    public static byte[] LargeDictionaryGeometry(int pointCount, int rowCount)
    {
        var line = new List<byte>([1, 2, 0, 0, 0, .. Int32Bytes(pointCount)]);
        for (var i = 0; i < pointCount; i++)
        {
            var value = DoubleBytes((double)i / (pointCount - 1));
            line.AddRange(value);
            line.AddRange(value);
        }

        return new ParquetFileBuilder(Geo)
            .AddRowGroup(rowCount, Geometry() with { Page = [1, .. Varint((ulong)rowCount << 1), 0], Dictionary = Geometry([.. line]).Page, DictionaryCount = 1, Encoding = 8 })
            .Build();
    }

    /// <summary>The values false, true and true: a dictionary page of booleans, whose bytes are 0b10 and hold 8 values each.</summary>
    public static byte[] BooleanDictionary(int length)
    {
        // The indexes 0, 1 and 9, of a bit width of 8: three runs of one value
        var dictionary = new byte[length];
        Array.Fill(dictionary, (byte)0b10);
        return WithValues(3, new Column("value", Boolean, [8, 1 << 1, 0, 1 << 1, 1, 1 << 1, 9]) { Dictionary = dictionary, DictionaryCount = length * 8, Encoding = 8 });
    }

    /// <summary>A column of bytes with the DELTA_BYTE_ARRAY encoding: the first value has a suffix, and the other ones are its prefix.</summary>
    public static byte[] LargeDeltaPrefix(int valueLength, int rowCount)
    {
        var data = new List<byte>();
        AddDelta(first: 0, valueLength);
        AddDelta(valueLength, -valueLength);
        data.AddRange(new byte[valueLength]);
        return new ParquetFileBuilder(Geo)
            .AddRowGroup(rowCount, Geometry() with { Page = [1, .. Varint((ulong)rowCount << 1), 0], Dictionary = Geometry(Point(1, 2)).Page, DictionaryCount = 1, Encoding = 8 }, new Column("value", ByteArray, [.. data]) { Encoding = 7 })
            .Build();

        // A value, then the same difference to the second one, and no difference after it: a block of one miniblock of 128 values
        void AddDelta(int first, int difference)
        {
            data.AddRange([.. Varint(128), 1, .. Varint((ulong)rowCount), .. Varint(ThriftStruct.ZigZag(first))]);
            for (var i = 1; i < rowCount; i += 128)
            {
                if (i is not 1)
                {
                    data.AddRange([0, 0]);
                    continue;
                }

                // The differences are the smallest one plus values of 32 bits
                data.AddRange([.. Varint(ThriftStruct.ZigZag(Math.Min(difference, 0))), 32]);
                for (var j = 0; j < 128; j++)
                {
                    data.AddRange(Int32Bytes((j is 0 ? difference : 0) - Math.Min(difference, 0)));
                }
            }
        }
    }

    /// <summary>Two columns whose chunks are the same bytes.</summary>
    public static byte[] OverlappingColumnChunks() => new ParquetFileBuilder(Geo)
        .AddRowGroup(1, Geometry(Point(1, 2)), new Column("value", Int32, [1, 0, 0, 0]), new Column("value2", Int32, []) { IsPreviousChunk = true })
        .Build();

    /// <summary>A column with the crypto metadata of an encrypted column, and random bytes.</summary>
    public static byte[] EncryptedColumn(bool hasMetadata) => WithValues(1, new Column("value", Int32, [0x3D, 0xD1, 0x5F, 0x77]) { IsEncrypted = true, HasMetadata = hasMetadata });

    /// <summary>A page of version 2 that only has nulls: its values take no byte, compressed or not.</summary>
    public static byte[] NullPage(int codec) => WithValues(3, new Column("value", Int32, [])
    {
        Codec = codec,
        IsNullable = true,
        Pages = [new DataPage(3, [3 << 1, 0]) { IsVersion2 = true, DefinitionLevelsLength = 2 }],
    });

    /// <summary>A geometry across the antimeridian, whose bbox has its xmin greater than its xmax, between others that hide it from the statistics.</summary>
    public static byte[] AntimeridianHiddenByOtherRows(bool isFloat, bool withStatistics) => WithCovering(
        [
            [
                (new GeoMultiPoint([new(170, 0), new(179.9, 1), new(-179.9, 1), new(-170, 0)]), new GeoBounds(170, 0, -170, 1)),
                (new GeoLineString([new(-175, 0), new(-172, 1)]), new GeoBounds(-175, 0, -172, 1)),
                (new GeoLineString([new(172, 0), new(175, 1)]), new GeoBounds(172, 0, 175, 1)),
            ],
            [(new GeoPoint(new(10, 0)), new GeoBounds(10, 0, 10, 0))],
        ], isFloat, withStatistics);

    /// <summary>Lines whose great-circle edges go past their ends: toward the North Pole, and across the antimeridian.</summary>
    public static byte[] SphericalEdges(bool withStatistics)
    {
        GeoGeometry[] lines = [new GeoLineString([new(-45, 60), new(45, 60)]), new GeoLineString([new(179, 0), new(-179, 0)])];
        return WithCovering([.. lines.Select(line => new[] { (line, line.GetBounds(GeoEdgeType.Geodesic)!.Value) })], isFloat: false, withStatistics, edges: "spherical");
    }

    /// <summary>Adds the edges to the metadata of the geometry columns.</summary>
    public static string WithEdges(string geo, string edges) => geo.Replace("\"encoding\"", $"\"edges\":\"{edges}\",\"encoding\"", StringComparison.Ordinal);

    /// <summary>Row groups of geometries with their bbox: an "id" column, the geometries and the bbox covering.</summary>
    public static byte[] WithCovering(IReadOnlyList<IReadOnlyList<(GeoGeometry Geometry, GeoBounds Bbox)>> rowGroups, bool isFloat, bool withStatistics, string? edges = null)
    {
        var builder = new ParquetFileBuilder(edges is null ? GeoWithCovering : WithEdges(GeoWithCovering, edges));
        var id = 0;
        foreach (var rows in rowGroups)
        {
            var ids = rows.SelectMany(_ => Int32Bytes(id++)).ToArray();
            builder.AddRowGroup(rows.Count,
                new Column("id", Int32, ids),
                Geometry([.. rows.Select(row => WellKnownBinary.Write(row.Geometry))]),
                Bbox("xmin", [.. rows.Select(row => row.Bbox.West)]),
                Bbox("ymin", [.. rows.Select(row => row.Bbox.South)]),
                Bbox("xmax", [.. rows.Select(row => row.Bbox.East)]),
                Bbox("ymax", [.. rows.Select(row => row.Bbox.North)]));
        }

        return builder.Build();

        // A writer rounds the numbers to the nearest float
        Column Bbox(string name, double[] values) => new("bbox." + name, isFloat ? Float : Double, [.. values.SelectMany(GetBytes)])
        {
            Min = withStatistics && values.Length > 0 ? GetBytes(values.Min()) : null,
            Max = withStatistics && values.Length > 0 ? GetBytes(values.Max()) : null,
        };

        byte[] GetBytes(double value)
        {
            if (!isFloat)
                return DoubleBytes(value);

            var result = new byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(result, (float)value);
            return result;
        }
    }

    public static byte[] Point(double x, double y) => [1, 1, 0, 0, 0, .. DoubleBytes(x), .. DoubleBytes(y)];

    /// <summary>A WKB line. <see cref="WellKnownBinary"/> does not write the positions that are not finite.</summary>
    public static byte[] Line(params GeoPosition[] positions) => [1, 2, 0, 0, 0, .. Int32Bytes(positions.Length), .. positions.SelectMany(position => (byte[])[.. DoubleBytes(position.Longitude), .. DoubleBytes(position.Latitude)])];

    /// <summary>A geometry column of WKB values.</summary>
    public static Column Geometry(params byte[][] values)
    {
        var page = new List<byte>();
        foreach (var value in values)
        {
            page.AddRange(Int32Bytes(value.Length));
            page.AddRange(value);
        }

        return new Column("geometry", ByteArray, [.. page]);
    }

    public ParquetFileBuilder AddRowGroup(int rowCount, params Column[] columns)
    {
        _columns = columns;
        _rowCount += rowCount;
        var chunks = columns.Select(column => WriteColumnChunk(column, rowCount)).ToArray();
        _rowGroups.Add(new ThriftStruct().AddList(1, chunks).AddInt64(2, 0).AddInt64(3, rowCount).ToArray());
        return this;
    }

    public byte[] Build()
    {
        var schema = new List<byte[]>();
        var topLevelCount = 0;
        string? group = null;
        foreach (var column in _columns)
        {
            var path = column.Path.Split('.');
            if (path.Length is 2 && path[0] != group)
            {
                group = path[0];
                topLevelCount++;
                schema.Add(new ThriftStruct().AddInt32(3, 0).AddString(4, group).AddInt32(5, _columns.Count(c => c.Path.StartsWith(group + ".", StringComparison.Ordinal))).ToArray());
            }
            else if (path.Length is 1)
            {
                topLevelCount++;
            }

            var element = new ThriftStruct().AddInt32(1, column.Type).AddInt32(2, column.TypeLength).AddInt32(3, column.IsNullable ? 1 : 0).AddString(4, path[^1]);
            schema.Add((column.LogicalType is null ? element : element.AddStruct(10, column.LogicalType)).ToArray());
        }

        schema.Insert(0, new ThriftStruct().AddString(4, "schema").AddInt32(5, topLevelCount).ToArray());
        var metadata = new ThriftStruct()
            .AddInt32(1, 2)
            .AddList(2, schema)
            .AddInt64(3, _rowCount)
            .AddList(4, _rowGroups)
            .AddList(5, [new ThriftStruct().AddString(1, "geo").AddString(2, _geo).ToArray()])
            .ToArray();
        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, metadata.Length);
        return [.. _file, .. metadata, .. length, .. "PAR1"u8];
    }

    public static byte[] WithValues(int count, Column column) => new ParquetFileBuilder(Geo)
        .AddRowGroup(count, Geometry([.. Enumerable.Range(0, count).Select(i => Point(i, i))]), column)
        .Build();

    private static byte[] Varint(ulong value)
    {
        var result = new List<byte>();
        for (; value >= 0x80; value >>= 7)
        {
            result.Add((byte)(value | 0x80));
        }

        return [.. result, (byte)value];
    }

    private static byte[] Int32Bytes(int value)
    {
        var result = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(result, value);
        return result;
    }

    private static byte[] DoubleBytes(double value)
    {
        var result = new byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(result, value);
        return result;
    }

    private byte[] WriteColumnChunk(Column column, int rowCount)
    {
        if (column.IsPreviousChunk)
            return new ThriftStruct().AddInt64(2, _previousChunk.Start).AddStruct(3, CreateMetadata(_previousChunk.Start, _previousChunk.Start, _previousChunk.Length)).ToArray();

        var start = (long)_file.Count;
        if (column.Dictionary is { } dictionary)
        {
            var dictionaryHeader = new ThriftStruct().AddInt32(1, column.DictionaryCount).AddInt32(2, 0).ToArray();
            _file.AddRange(new ThriftStruct().AddInt32(1, 2).AddInt32(2, dictionary.Length).AddInt32(3, dictionary.Length).AddStruct(7, dictionaryHeader).ToArray());
            _file.AddRange(dictionary);
        }

        var pageStart = _file.Count;
        foreach (var page in column.Pages ?? [new DataPage(rowCount, column.Page) { UncompressedLength = column.UncompressedLength }])
        {
            var header = new ThriftStruct().AddInt32(1, page.IsVersion2 ? 3 : 0).AddInt32(2, page.UncompressedLength ?? page.Data.Length).AddInt32(3, page.Data.Length);
            if (page.IsVersion2)
            {
                // The number of nulls (2) is not read
                header.AddStruct(8, new ThriftStruct().AddInt32(1, page.Count).AddInt32(2, 0).AddInt32(3, page.Count).AddInt32(4, column.Encoding).AddInt32(5, page.DefinitionLevelsLength).AddInt32(6, 0).AddBoolean(7, page.IsCompressed).ToArray());
            }
            else
            {
                header.AddStruct(5, new ThriftStruct().AddInt32(1, page.Count).AddInt32(2, column.Encoding).AddInt32(3, 3).AddInt32(4, 3).ToArray());
            }

            _file.AddRange(header.ToArray());
            _file.AddRange(page.Data);
        }

        _previousChunk = (start, column.ChunkLength ?? (_file.Count - start));
        var chunk = new ThriftStruct().AddInt64(2, start);
        if (column.HasMetadata)
        {
            chunk.AddStruct(3, CreateMetadata(start, pageStart, _previousChunk.Length));
        }

        if (column.IsEncrypted)
        {
            // ENCRYPTION_WITH_FOOTER_KEY, an empty structure
            chunk.AddStruct(8, new ThriftStruct().AddStruct(1, [0]).ToArray());
        }

        return chunk.ToArray();

        byte[] CreateMetadata(long start, long pageStart, long length)
        {
            var metadata = new ThriftStruct()
                .AddInt32(1, column.Type)
                .AddInt32List(2, [column.Encoding])
                .AddStringList(3, column.Path.Split('.'))
                .AddInt32(4, column.Codec)
                .AddInt64(5, column.ValueCount ?? rowCount)
                .AddInt64(6, length)
                .AddInt64(7, length)
                .AddInt64(9, pageStart);
            if (column.Dictionary is not null)
            {
                metadata.AddInt64(11, start);
            }

            if (column.Min is not null && column.Max is not null)
            {
                metadata.AddStruct(12, new ThriftStruct().AddBinary(5, column.Max).AddBinary(6, column.Min).ToArray());
            }

            return metadata.ToArray();
        }
    }

    /// <summary>A column of a row group. A dot separates the name of a structure from the name of its field.</summary>
    internal sealed record Column(string Path, int Type, byte[] Page)
    {
        public int TypeLength { get; init; }

        public byte[]? LogicalType { get; init; }

        public int Encoding { get; init; }

        public int Codec { get; init; }

        public int? UncompressedLength { get; init; }

        public byte[]? Dictionary { get; init; }

        public int DictionaryCount { get; init; }

        public bool IsNullable { get; init; }

        /// <summary>The data pages of the column chunk, instead of one page of version 1 with <see cref="Page"/>.</summary>
        public DataPage[]? Pages { get; init; }

        /// <summary>The number of values that the metadata declares, instead of the number of rows.</summary>
        public long? ValueCount { get; init; }

        /// <summary>The length of the column chunk that the metadata declares, instead of the one of its pages.</summary>
        public long? ChunkLength { get; init; }

        /// <summary>The column chunk is the bytes of the previous one.</summary>
        public bool IsPreviousChunk { get; init; }

        public bool IsEncrypted { get; init; }

        public bool HasMetadata { get; init; } = true;

        public byte[]? Min { get; init; }

        public byte[]? Max { get; init; }
    }

    /// <summary>A data page: its number of values, nulls included, and its data, which starts with the definition levels of a nullable column.</summary>
    internal sealed record DataPage(int Count, byte[] Data)
    {
        public bool IsVersion2 { get; init; }

        /// <summary>The length of the definition levels of a page of version 2.</summary>
        public int DefinitionLevelsLength { get; init; }

        /// <summary>The is_compressed flag of a page of version 2.</summary>
        public bool IsCompressed { get; init; } = true;

        public int? UncompressedLength { get; init; }
    }

    // A structure of the Thrift compact protocol: the fields are added by increasing identifier
    private sealed class ThriftStruct
    {
        private readonly List<byte> _data = [];
        private int _lastId;

        public ThriftStruct AddInt32(int id, int value) => AddHeader(id, 5).AddVarint(ZigZag(value));

        public ThriftStruct AddInt64(int id, long value) => AddHeader(id, 6).AddVarint(ZigZag(value));

        // The type of the field is its value
        public ThriftStruct AddBoolean(int id, bool value) => AddHeader(id, value ? 1 : 2);

        public ThriftStruct AddString(int id, string value) => AddBinary(id, Encoding.UTF8.GetBytes(value));

        public ThriftStruct AddBinary(int id, byte[] value) => AddHeader(id, 8).AddVarint((ulong)value.Length).AddBytes(value);

        public ThriftStruct AddStruct(int id, byte[] value) => AddHeader(id, 12).AddBytes(value);

        public ThriftStruct AddList(int id, IReadOnlyList<byte[]> structures)
        {
            AddHeader(id, 9).AddListHeader(structures.Count, 12);
            foreach (var structure in structures)
            {
                AddBytes(structure);
            }

            return this;
        }

        public ThriftStruct AddInt32List(int id, int[] values)
        {
            AddHeader(id, 9).AddListHeader(values.Length, 5);
            foreach (var value in values)
            {
                AddVarint(ZigZag(value));
            }

            return this;
        }

        public ThriftStruct AddStringList(int id, string[] values)
        {
            AddHeader(id, 9).AddListHeader(values.Length, 8);
            foreach (var value in values)
            {
                var bytes = Encoding.UTF8.GetBytes(value);
                AddVarint((ulong)bytes.Length).AddBytes(bytes);
            }

            return this;
        }

        public byte[] ToArray() => [.. _data, 0];

        public static ulong ZigZag(long value) => (ulong)((value << 1) ^ (value >> 63));

        private ThriftStruct AddHeader(int id, int type)
        {
            _data.Add((byte)(((id - _lastId) << 4) | type));
            _lastId = id;
            return this;
        }

        private void AddListHeader(int count, int type)
        {
            if (count < 15)
            {
                _data.Add((byte)((count << 4) | type));
                return;
            }

            _data.Add((byte)(0xF0 | type));
            AddVarint((ulong)count);
        }

        private ThriftStruct AddVarint(ulong value)
        {
            while (value >= 0x80)
            {
                _data.Add((byte)(value | 0x80));
                value >>= 7;
            }

            _data.Add((byte)value);
            return this;
        }

        private ThriftStruct AddBytes(byte[] value)
        {
            _data.AddRange(value);
            return this;
        }
    }
}
