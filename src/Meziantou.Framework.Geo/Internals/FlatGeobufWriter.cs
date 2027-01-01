using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>Writes FlatGeobuf data: the signature, the header, the optional index, then the size-prefixed features.</summary>
internal static class FlatGeobufWriter
{
    // The index of a column has 16 bits
    private const int MaxColumnCount = ushort.MaxValue + 1;

    public static void Write(GeoFeatureCollection features, Stream stream, FlatGeobufWriterOptions options)
    {
        foreach (var segment in WriteSegments(features, options))
        {
            stream.Write(segment);
        }
    }

    /// <summary>Writes the data to a file. The existing file is only replaced when the features can be written.</summary>
    public static void Write(GeoFeatureCollection features, string path, FlatGeobufWriterOptions options)
    {
        var segments = WriteSegments(features, options);
        using var stream = File.Create(path);
        foreach (var segment in segments)
        {
            stream.Write(segment);
        }
    }

    /// <summary>Writes the data in an array of its length: no stream that grows and is copied at the end.</summary>
    public static byte[] Write(GeoFeatureCollection features, FlatGeobufWriterOptions options)
    {
        var segments = WriteSegments(features, options);
        var length = 0L;
        foreach (var segment in segments)
        {
            length += segment.Length;
        }

        // Too large for an array: the stream reports it, as it always did
        if (length > Array.MaxLength)
        {
            using var stream = new MemoryStream();
            foreach (var segment in segments)
            {
                stream.Write(segment);
            }

            return stream.ToArray();
        }

        var result = new byte[length];
        var offset = 0;
        foreach (var segment in segments)
        {
            segment.CopyTo(result, offset);
            offset += segment.Length;
        }

        return result;
    }

    /// <summary>Gets the parts of the data, in order: the signature, the header, the optional index, then the features.</summary>
    private static List<byte[]> WriteSegments(GeoFeatureCollection features, FlatGeobufWriterOptions options)
    {
        var geometryTypes = features
            .Where(feature => feature.Geometry is { IsEmpty: false })
            .Select(feature => GetGeometryType(feature.Geometry!))
            .Distinct()
            .ToList();
        var headerType = geometryTypes.Count == 1 ? geometryTypes[0] : FlatGeobufFormat.GeometryUnknown;
        var (hasAltitude, hasMeasure) = (false, false);
        foreach (var feature in features)
        {
            if (feature.Geometry is not null)
            {
                if (IsNestedTooDeeply(feature.Geometry, depth: 0))
                    throw new ArgumentException("A feature has geometry collections nested too deeply for FlatGeobuf: 64 levels at most.", nameof(features));

                var (geometryHasAltitude, geometryHasMeasure) = GeoPositionSpans.GetDimensions(feature.Geometry);
                hasAltitude |= geometryHasAltitude;
                hasMeasure |= geometryHasMeasure;
            }
        }

        var dimensions = new FlatGeobufDimensions(hasAltitude, hasMeasure);

        // The index requires the features in its order, along a Hilbert curve, and a box for each of them
        var boxes = features.Select(feature => feature.Geometry is { IsEmpty: false } geometry ? geometry.GetBounds() : null).ToArray();
        var hasIndex = options.IncludeSpatialIndex && features.Count > 0 && boxes.All(box => box is not null);
        int[] order = hasIndex ? PackedRTree.GetHilbertOrder([.. boxes.Select(box => box!.Value)]) : [.. Enumerable.Range(0, features.Count)];

        // The columns in the order the written features have them, so that writing what is read gives the same columns
        var columns = GetColumns(order.Select(i => features[i]));
        if (columns.Count > MaxColumnCount)
            throw new ArgumentException("The features have too many different properties for FlatGeobuf: 65,536 at most.", nameof(features));

        var buffers = new byte[features.Count][];
        var offsets = new long[features.Count];
        var offset = 0L;
        for (var i = 0; i < order.Length; i++)
        {
            buffers[i] = WriteFeature(features[order[i]], columns, headerType, dimensions);
            offsets[i] = offset;
            offset += buffers[i].Length;
        }

        var header = new FlatBufferTableBuilder();
        if ((options.Name ?? features.Name) is { } name)
        {
            header.AddString(FlatGeobufFormat.HeaderName, name);
        }

        if (features.GetBounds() is { } envelope)
        {
            header.AddDoubles(FlatGeobufFormat.HeaderEnvelope, [envelope.West, envelope.South, envelope.East, envelope.North]);
        }

        header.AddByte(FlatGeobufFormat.HeaderGeometryType, headerType);
        if (dimensions.HasZ)
        {
            header.AddBool(FlatGeobufFormat.HeaderHasZ, value: true);
        }

        if (dimensions.HasM)
        {
            header.AddBool(FlatGeobufFormat.HeaderHasM, value: true);
        }

        if (columns.Count > 0)
        {
            header.AddTables(FlatGeobufFormat.HeaderColumns, [.. columns.Select(column =>
            {
                var table = new FlatBufferTableBuilder();
                table.AddString(FlatGeobufFormat.ColumnName, column.Name);
                table.AddByte(FlatGeobufFormat.ColumnType, column.Type);
                return table;
            })]);
        }

        header.AddUInt64(FlatGeobufFormat.HeaderFeaturesCount, (ulong)features.Count);
        header.AddUInt16(FlatGeobufFormat.HeaderIndexNodeSize, hasIndex ? options.IndexNodeSize : (ushort)0);

        var crs = new FlatBufferTableBuilder();
        crs.AddString(FlatGeobufFormat.CrsOrganization, "EPSG");
        crs.AddInt32(FlatGeobufFormat.CrsCode, 4326);
        crs.AddString(FlatGeobufFormat.CrsName, "WGS 84");
        header.AddTable(FlatGeobufFormat.HeaderCrs, crs);
        if (options.Title is { } title)
        {
            header.AddString(FlatGeobufFormat.HeaderTitle, title);
        }

        if (options.Description is { } description)
        {
            header.AddString(FlatGeobufFormat.HeaderDescription, description);
        }

        var headerBytes = FlatBufferBuilder.BuildSizePrefixed(header);
        if (headerBytes.Length - 4 > FlatGeobufReader.MaxHeaderLength)
            throw new ArgumentException("The header of the FlatGeobuf data would be too large: the names of the properties, the name, the title and the description take 10 MB at most.", nameof(features));

        var segments = new List<byte[]>(buffers.Length + 3)
        {
            new byte[] { (byte)'f', (byte)'g', (byte)'b', FlatGeobufFormat.MajorVersion, (byte)'f', (byte)'g', (byte)'b', FlatGeobufFormat.PatchVersion },
            headerBytes,
        };

        if (hasIndex)
        {
            segments.Add(PackedRTree.Write([.. order.Select(i => boxes[i]!.Value)], offsets, options.IndexNodeSize));
        }

        segments.AddRange(buffers);
        return segments;
    }

    private static bool IsNestedTooDeeply(GeoGeometry geometry, int depth) => depth > FlatGeobufReader.MaxDepth || geometry switch
    {
        GeoGeometryCollection collection => collection.Geometries.Any(part => IsNestedTooDeeply(part, depth + 1)),
        GeoMultiPolygon { Polygons.Count: > 0 } => depth == FlatGeobufReader.MaxDepth,
        _ => false,
    };

    private static byte[] WriteFeature(GeoFeature feature, List<Column> columns, byte headerType, FlatGeobufDimensions dimensions)
    {
        var table = new FlatBufferTableBuilder();
        if (feature.Geometry is { IsEmpty: false } geometry)
        {
            table.AddTable(FlatGeobufFormat.FeatureGeometry, WriteGeometry(geometry, dimensions, writeType: headerType == FlatGeobufFormat.GeometryUnknown));
        }

        var properties = WriteProperties(feature, columns);
        if (properties.Length > 0)
        {
            table.AddBytes(FlatGeobufFormat.FeatureProperties, properties);
        }

        return FlatBufferBuilder.BuildSizePrefixed(table);
    }

    private static FlatBufferTableBuilder WriteGeometry(GeoGeometry geometry, FlatGeobufDimensions dimensions, bool writeType)
    {
        var table = new FlatBufferTableBuilder();
        var type = GetGeometryType(geometry);
        switch (geometry)
        {
            case GeoPoint point:
                AddPositions(table, [point.Position], dimensions);
                break;

            case GeoMultiPoint multiPoint:
                AddPositions(table, multiPoint.PositionArray, dimensions);
                break;

            case GeoLineString lineString:
                AddPositions(table, lineString.PositionArray, dimensions);
                break;

            case GeoMultiLineString multiLineString:
                AddParts(table, Array.ConvertAll(multiLineString.LineStringArray, lineString => lineString.PositionArray), dimensions);
                break;

            case GeoPolygon polygon:
                AddParts(table, Array.ConvertAll(polygon.RingArrays, GeoRings.Close), dimensions);
                break;

            case GeoMultiPolygon multiPolygon:
                table.AddTables(FlatGeobufFormat.GeometryParts, [.. multiPolygon.Polygons.Select(polygon => WriteGeometry(polygon, dimensions, writeType: true))]);
                break;

            case GeoGeometryCollection collection:
                table.AddTables(FlatGeobufFormat.GeometryParts, [.. collection.Geometries.Select(part => WriteGeometry(part, dimensions, writeType: true))]);
                break;
        }

        if (writeType)
        {
            table.AddByte(FlatGeobufFormat.GeometryType, type);
        }

        return table;
    }

    private static void AddParts(FlatBufferTableBuilder table, GeoPosition[][] parts, FlatGeobufDimensions dimensions)
    {
        // The positions of the parts, one after the other, copied in an array of their total length
        var count = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            count += parts[i].Length;
        }

        var positions = new GeoPosition[count];
        var offset = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            part.CopyTo(positions, offset);
            offset += part.Length;
        }

        AddPositions(table, positions, dimensions);

        // One part needs no ends
        if (parts.Length > 1)
        {
            var ends = new uint[parts.Length];
            var end = 0u;
            for (var i = 0; i < parts.Length; i++)
            {
                end += (uint)parts[i].Length;
                ends[i] = end;
            }

            table.AddUInt32s(FlatGeobufFormat.GeometryEnds, ends);
        }
    }

    private static void AddPositions(FlatBufferTableBuilder table, GeoPosition[] positions, FlatGeobufDimensions dimensions)
    {
        var xy = new double[positions.Length * 2];
        for (var i = 0; i < positions.Length; i++)
        {
            xy[2 * i] = positions[i].Longitude;
            xy[(2 * i) + 1] = positions[i].Latitude;
        }

        table.AddDoubles(FlatGeobufFormat.GeometryXY, xy);
        if (dimensions.HasZ)
        {
            table.AddDoubles(FlatGeobufFormat.GeometryZ, [.. positions.Select(position => position.Altitude ?? 0)]);
        }

        if (dimensions.HasM)
        {
            table.AddDoubles(FlatGeobufFormat.GeometryM, [.. positions.Select(position => position.Measure ?? double.NaN)]);
        }
    }

    private static byte GetGeometryType(GeoGeometry geometry) => geometry switch
    {
        GeoPoint => FlatGeobufFormat.GeometryPoint,
        GeoMultiPoint => FlatGeobufFormat.GeometryMultiPoint,
        GeoLineString => FlatGeobufFormat.GeometryLineString,
        GeoMultiLineString => FlatGeobufFormat.GeometryMultiLineString,
        GeoPolygon => FlatGeobufFormat.GeometryPolygon,
        GeoMultiPolygon => FlatGeobufFormat.GeometryMultiPolygon,
        _ => FlatGeobufFormat.GeometryCollection,
    };

    private static byte[] WriteProperties(GeoFeature feature, List<Column> columns)
    {
        using var stream = new MemoryStream();
        Span<byte> scratch = stackalloc byte[8];
        for (var index = 0; index < columns.Count; index++)
        {
            var column = columns[index];
            if (!feature.Properties.TryGetValue(column.Name, out var value) || GetKind(value) is null)
                continue;

            BinaryPrimitives.WriteUInt16LittleEndian(scratch, (ushort)index);
            stream.Write(scratch[..2]);
            switch (column.Type)
            {
                case FlatGeobufFormat.ColumnBool:
                    stream.WriteByte(value is true or JsonElement { ValueKind: JsonValueKind.True } ? (byte)1 : (byte)0);
                    break;
                case FlatGeobufFormat.ColumnByte:
                    stream.WriteByte((byte)(sbyte)value!);
                    break;
                case FlatGeobufFormat.ColumnUByte:
                    stream.WriteByte((byte)value!);
                    break;
                case FlatGeobufFormat.ColumnShort:
                    BinaryPrimitives.WriteInt16LittleEndian(scratch, (short)value!);
                    stream.Write(scratch[..2]);
                    break;
                case FlatGeobufFormat.ColumnUShort:
                    BinaryPrimitives.WriteUInt16LittleEndian(scratch, (ushort)value!);
                    stream.Write(scratch[..2]);
                    break;
                case FlatGeobufFormat.ColumnInt:
                    BinaryPrimitives.WriteInt32LittleEndian(scratch, (int)value!);
                    stream.Write(scratch[..4]);
                    break;
                case FlatGeobufFormat.ColumnUInt:
                    BinaryPrimitives.WriteUInt32LittleEndian(scratch, (uint)value!);
                    stream.Write(scratch[..4]);
                    break;
                case FlatGeobufFormat.ColumnLong:
                    BinaryPrimitives.WriteInt64LittleEndian(scratch, Convert.ToInt64(value, CultureInfo.InvariantCulture));
                    stream.Write(scratch[..8]);
                    break;
                case FlatGeobufFormat.ColumnULong:
                    BinaryPrimitives.WriteUInt64LittleEndian(scratch, Convert.ToUInt64(value, CultureInfo.InvariantCulture));
                    stream.Write(scratch[..8]);
                    break;
                case FlatGeobufFormat.ColumnFloat:
                    BinaryPrimitives.WriteSingleLittleEndian(scratch, value switch
                    {
                        Half half => (float)half,
#if NET11_0_OR_GREATER
                        System.Numerics.BFloat16 bfloat16 => (float)bfloat16,
#endif
                        _ => (float)value!,
                    });
                    stream.Write(scratch[..4]);
                    break;
                case FlatGeobufFormat.ColumnDouble:
                    GeoPropertyValue.TryGetNumber(value, out var number);
                    BinaryPrimitives.WriteDoubleLittleEndian(scratch, number);
                    stream.Write(scratch[..8]);
                    break;
                case FlatGeobufFormat.ColumnBinary:
                    WriteSized(stream, (byte[])value!);
                    break;
                case FlatGeobufFormat.ColumnJson:
                    WriteSized(stream, Encoding.UTF8.GetBytes(((JsonElement)value!).GetRawText()));
                    break;
                case FlatGeobufFormat.ColumnDateTime:
                    WriteSized(stream, Encoding.UTF8.GetBytes(FormatDateTime(value!)));
                    break;
                default:
                    WriteSized(stream, Encoding.UTF8.GetBytes(GeoPropertyValue.ToText(value) ?? ""));
                    break;
            }
        }

        return stream.ToArray();

        // ISO 8601 to the millisecond: GDAL reads at most 32 characters
        static string FormatDateTime(object value) => value switch
        {
            DateTimeOffset { Offset.Ticks: 0 } dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd'T'HH:mm:ss.FFF'Z'", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFzzz", CultureInfo.InvariantCulture),
            DateTime { Kind: DateTimeKind.Utc } dateTime => dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFF'Z'", CultureInfo.InvariantCulture),
            DateTime { Kind: DateTimeKind.Local } dateTime => dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFzzz", CultureInfo.InvariantCulture),
            DateTime dateTime => dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFF", CultureInfo.InvariantCulture),
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => GeoPropertyValue.ToText(value) ?? "",
        };

        static void WriteSized(Stream stream, byte[] bytes)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)bytes.Length);
            stream.Write(length);
            stream.Write(bytes);
        }
    }

    /// <summary>Gets the columns: the property names in the order they are first seen, each typed by its non-null values.</summary>
    private static List<Column> GetColumns(IEnumerable<GeoFeature> features)
    {
        var types = new Dictionary<string, ColumnType>(StringComparer.Ordinal);
        var names = new List<string>();
        foreach (var feature in features)
        {
            foreach (var (name, value) in feature.Properties)
            {
                ref var type = ref CollectionsMarshal.GetValueRefOrAddDefault(types, name, out var exists);
                if (!exists)
                {
                    names.Add(name);
                }

                type.Kind = Merge(type.Kind, GetKind(value));
                type.HasNegativeInteger |= value is sbyte or short or int or long && Convert.ToInt64(value, CultureInfo.InvariantCulture) < 0;
                type.HasIntegerAboveLong |= value is > (ulong)long.MaxValue;
            }
        }

        return [.. names.Select(name => new Column(name, Resolve(types[name])))];

        // The type of integers of different types depends on all their values: it does not depend on the order of the features
        static byte Resolve(ColumnType type) => type switch
        {
            { Kind: null } => FlatGeobufFormat.ColumnString,
            { Kind: FlatGeobufFormat.ColumnLong, HasIntegerAboveLong: true } => type.HasNegativeInteger ? FlatGeobufFormat.ColumnDouble : FlatGeobufFormat.ColumnULong,
            _ => type.Kind.Value,
        };

        static byte? Merge(byte? current, byte? kind)
        {
            if (kind is null)
                return current;

            if (current is null || current == kind)
                return kind;

            if (IsInteger(current.Value) && IsInteger(kind.Value))
                return FlatGeobufFormat.ColumnLong;

            if (IsNumber(current.Value) && IsNumber(kind.Value))
                return FlatGeobufFormat.ColumnDouble;

            return FlatGeobufFormat.ColumnString;
        }

        static bool IsInteger(byte kind) => kind is >= FlatGeobufFormat.ColumnByte and <= FlatGeobufFormat.ColumnULong and not FlatGeobufFormat.ColumnBool;

        static bool IsNumber(byte kind) => IsInteger(kind) || kind is FlatGeobufFormat.ColumnFloat or FlatGeobufFormat.ColumnDouble;
    }

    /// <summary>Gets the column type of a value, or <see langword="null"/> for a value that is not written.</summary>
    private static byte? GetKind(object? value) => value switch
    {
        null => null,
        bool => FlatGeobufFormat.ColumnBool,
        sbyte => FlatGeobufFormat.ColumnByte,
        byte => FlatGeobufFormat.ColumnUByte,
        short => FlatGeobufFormat.ColumnShort,
        ushort => FlatGeobufFormat.ColumnUShort,
        int => FlatGeobufFormat.ColumnInt,
        uint => FlatGeobufFormat.ColumnUInt,
        long => FlatGeobufFormat.ColumnLong,
        ulong => FlatGeobufFormat.ColumnULong,
        float or Half => FlatGeobufFormat.ColumnFloat,
        double or decimal => FlatGeobufFormat.ColumnDouble,
#if NET11_0_OR_GREATER
        System.Numerics.BFloat16 => FlatGeobufFormat.ColumnFloat,
        System.Numerics.Decimal32 or System.Numerics.Decimal64 or System.Numerics.Decimal128 => FlatGeobufFormat.ColumnDouble,
#endif
        DateTime or DateTimeOffset or DateOnly => FlatGeobufFormat.ColumnDateTime,
        byte[] => FlatGeobufFormat.ColumnBinary,
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        JsonElement { ValueKind: JsonValueKind.Number } => FlatGeobufFormat.ColumnDouble,
        JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } => FlatGeobufFormat.ColumnBool,
        JsonElement { ValueKind: JsonValueKind.Object or JsonValueKind.Array } => FlatGeobufFormat.ColumnJson,
        _ => FlatGeobufFormat.ColumnString,
    };

    private readonly record struct Column(string Name, byte Type);

    /// <summary>The type of the values of a column that are already seen.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct ColumnType
    {
        /// <summary>The type, <see cref="FlatGeobufFormat.ColumnLong"/> for integers of different types, or <see langword="null"/> without any value.</summary>
        public byte? Kind;

        public bool HasNegativeInteger;

        /// <summary>A value indicating whether an integer is larger than <see cref="long.MaxValue"/>.</summary>
        public bool HasIntegerAboveLong;
    }
}
