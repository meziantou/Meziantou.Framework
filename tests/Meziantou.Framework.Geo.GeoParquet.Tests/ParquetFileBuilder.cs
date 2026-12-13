using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.Geo.Tests;

/// <summary>
/// Builds GeoParquet files whose pages are given byte by byte, for what pyarrow does not write: a column chunk is one data
/// page (version 1), or the data pages of <see cref="Column.Pages"/>, after a dictionary page when there is one.
/// </summary>
internal sealed class ParquetFileBuilder
{
    public const int Int32 = 1;
    public const int Int64 = 2;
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

    public ParquetFileBuilder(string geo)
    {
        _geo = geo;
    }

    // The values of LogicalType: FLOAT16 (15), and TIMESTAMP (8) of nanoseconds adjusted to UTC
    public static byte[] Float16Type => [0xFC, 0x00, 0x00];

    public static byte[] TimestampNanosUtcType => [0x8C, 0x11, 0x1C, 0x3C, 0x00, 0x00, 0x00, 0x00];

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

    public static byte[] Point(double x, double y) => [1, 1, 0, 0, 0, .. DoubleBytes(x), .. DoubleBytes(y)];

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

    private static byte[] WithValues(int count, Column column) => new ParquetFileBuilder(Geo)
        .AddRowGroup(count, Geometry([.. Enumerable.Range(0, count).Select(i => Point(i, i))]), column)
        .Build();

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

        var length = _file.Count - start;
        var metadata = new ThriftStruct()
            .AddInt32(1, column.Type)
            .AddInt32List(2, [column.Encoding])
            .AddStringList(3, column.Path.Split('.'))
            .AddInt32(4, column.Codec)
            .AddInt64(5, rowCount)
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

        return new ThriftStruct().AddInt64(2, start).AddStruct(3, metadata.ToArray()).ToArray();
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

        private static ulong ZigZag(long value) => (ulong)((value << 1) ^ (value >> 63));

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
