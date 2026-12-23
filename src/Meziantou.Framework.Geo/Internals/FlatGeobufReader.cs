using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>Reads FlatGeobuf data: the signature, the header, the optional index, then the size-prefixed features.</summary>
internal static class FlatGeobufReader
{
    public const int PrefixLength = 12;

    // The reference implementation and GDAL refuse larger headers too
    public const int MaxHeaderLength = 10 * 1024 * 1024;

    // The depth of a geometry that is not in a collection is 0
    public const int MaxDepth = 64;

    public static GeoFeatureCollection Read(ReadOnlySpan<byte> data, GeoBounds? bounds)
    {
        var span = data;
        if (span.Length < PrefixLength)
            throw new FormatException("The data is not FlatGeobuf: it does not start with the signature of the format.");

        var headerSize = ReadHeaderLength(span);
        if (headerSize > span.Length - PrefixLength)
            throw new FormatException("The header of the FlatGeobuf data is truncated.");

        var header = ReadHeader(data.Slice(PrefixLength, headerSize));
        var count = header.FeatureCount;
        var nodeSize = header.IndexNodeSize;
        var position = (long)PrefixLength + headerSize;
        var index = ReadOnlySpan<byte>.Empty;
        if (header.HasIndex)
        {
            var indexSize = PackedRTree.GetSize(count, nodeSize);
            if (indexSize > span.Length - position)
                throw new FormatException("The index of the FlatGeobuf data is truncated.");

            index = span.Slice((int)position, (int)indexSize);
            position += indexSize;
        }

        var features = new GeoFeatureCollection { Name = header.Name };
        var dataStart = (int)position;
        if (bounds is { } box && !index.IsEmpty)
        {
            var end = 0L;
            foreach (var offset in PackedRTree.Search(index, count, nodeSize, box))
            {
                ValidateFeatureOffset(offset, end, span.Length - dataStart);
                features.Add(ReadFeature(data, dataStart + (int)offset, header, out var featureEnd));
                end = featureEnd - dataStart;
            }

            return features;
        }

        var read = 0UL;
        var current = dataStart;
        while (current < span.Length && (count == 0 || read < count))
        {
            var feature = ReadFeature(data, current, header, out var next);
            current = next;
            read++;
            if (bounds is { } filter && !Intersects(filter, feature))
                continue;

            features.Add(feature);
        }

        if (count != 0 && read < count)
            throw new FormatException("The FlatGeobuf data has fewer features than its header declares.");

        return features;
    }

    /// <summary>Checks the offset of a feature that the index gives, in increasing order: the features do not share their data, so that the size of the result is not larger than the one of the data.</summary>
    /// <param name="offset">The offset of the feature.</param>
    /// <param name="previousEnd">The offset of the end of the previous feature.</param>
    /// <param name="length">The length of the data of the features.</param>
    public static void ValidateFeatureOffset(long offset, long previousEnd, long length)
    {
        if (offset < 0 || offset > length)
            throw new FormatException("The index of the FlatGeobuf data refers to a feature outside of the data.");

        if (offset < previousEnd)
            throw new FormatException("The index of the FlatGeobuf data refers several times to the same feature.");
    }

    /// <summary>Checks the signature of the first 12 bytes of the data, and returns the length of the header that follows.</summary>
    public static int ReadHeaderLength(ReadOnlySpan<byte> prefix)
    {
        if (prefix[0] != 'f' || prefix[1] != 'g' || prefix[2] != 'b' || prefix[4] != 'f' || prefix[5] != 'g' || prefix[6] != 'b')
            throw new FormatException("The data is not FlatGeobuf: it does not start with the signature of the format.");

        if (prefix[3] != FlatGeobufFormat.MajorVersion)
            throw new FormatException($"The version {prefix[3]} of FlatGeobuf is not supported: only version {FlatGeobufFormat.MajorVersion} is.");

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[8..]);
        if (headerSize > MaxHeaderLength)
            throw new FormatException("The header of the FlatGeobuf data is too large.");

        return (int)headerSize;
    }

    /// <summary>Reads the header, without its size prefix.</summary>
    public static Header ReadHeader(ReadOnlySpan<byte> data)
    {
        var remaining = FlatBufferTable.GetReadLimit(data);
        var header = FlatBufferTable.GetRoot(data, ref remaining);
        return new Header(
            header.GetString(FlatGeobufFormat.HeaderName),
            header.GetByte(FlatGeobufFormat.HeaderGeometryType),
            new FlatGeobufDimensions(header.GetBool(FlatGeobufFormat.HeaderHasZ), header.GetBool(FlatGeobufFormat.HeaderHasM)),
            ReadColumns(header),
            header.GetUInt64(FlatGeobufFormat.HeaderFeaturesCount),
            header.GetUInt16(FlatGeobufFormat.HeaderIndexNodeSize, defaultValue: 16));
    }

    /// <summary>Reads a feature, without its size prefix.</summary>
    public static GeoFeature ReadFeature(ReadOnlySpan<byte> data, Header header)
    {
        var remaining = FlatBufferTable.GetReadLimit(data);
        var feature = FlatBufferTable.GetRoot(data, ref remaining);
        var featureColumns = feature.Has(FlatGeobufFormat.FeatureColumns) ? ReadColumns(feature, FlatGeobufFormat.FeatureColumns) : header.Columns;
        GeoGeometry? geometry = null;
        if (feature.TryGetTable(FlatGeobufFormat.FeatureGeometry, out var table))
        {
            geometry = ReadGeometry(table, header.GeometryType, header.Dimensions, depth: 0);
        }

        var properties = ReadProperties(feature.GetVectorBytes(FlatGeobufFormat.FeatureProperties, elementSize: 1, out _), featureColumns);
        return new GeoFeature(geometry, properties);
    }

    /// <summary>Gets a value that indicates whether the bounds of the geometry of a feature intersect a box.</summary>
    public static bool Intersects(GeoBounds box, GeoFeature feature) =>
        feature.Geometry?.GetBounds() is { } bounds && box.Intersects(bounds);

    private static GeoFeature ReadFeature(ReadOnlySpan<byte> data, int position, Header header, out int next)
    {
        var span = data;
        if (position > span.Length - 4)
            throw new FormatException("A feature of the FlatGeobuf data is truncated.");

        var size = BinaryPrimitives.ReadUInt32LittleEndian(span[position..]);
        if (size > span.Length - position - 4)
            throw new FormatException("A feature of the FlatGeobuf data is truncated.");

        next = position + 4 + (int)size;
        return ReadFeature(data.Slice(position + 4, (int)size), header);
    }

    private static Column[] ReadColumns(FlatBufferTable table, int field = FlatGeobufFormat.HeaderColumns)
    {
        var vector = table.GetTableVector(field);
        var columns = new Column[vector.Count];
        for (var i = 0; i < columns.Length; i++)
        {
            var column = vector[i];
            columns[i] = new Column(
                column.GetString(FlatGeobufFormat.ColumnName) ?? throw new FormatException("A column of the FlatGeobuf data has no name."),
                column.GetByte(FlatGeobufFormat.ColumnType));
        }

        return columns;
    }

    private static Dictionary<string, object?> ReadProperties(ReadOnlySpan<byte> bytes, Column[] columns)
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        var position = 0;
        // A trailing byte, too short for the index of a column, is padding, as GDAL reads it
        while (position + 2 <= bytes.Length)
        {
            var index = BinaryPrimitives.ReadUInt16LittleEndian(Take(bytes, ref position, 2));
            if (index >= columns.Length)
                throw new FormatException("A property of the FlatGeobuf data refers to a column that does not exist.");

            var column = columns[index];
            properties[column.Name] = column.Type switch
            {
                FlatGeobufFormat.ColumnByte => (sbyte)Take(bytes, ref position, 1)[0],
                FlatGeobufFormat.ColumnUByte => Take(bytes, ref position, 1)[0],
                FlatGeobufFormat.ColumnBool => Take(bytes, ref position, 1)[0] != 0,
                FlatGeobufFormat.ColumnShort => BinaryPrimitives.ReadInt16LittleEndian(Take(bytes, ref position, 2)),
                FlatGeobufFormat.ColumnUShort => BinaryPrimitives.ReadUInt16LittleEndian(Take(bytes, ref position, 2)),
                FlatGeobufFormat.ColumnInt => BinaryPrimitives.ReadInt32LittleEndian(Take(bytes, ref position, 4)),
                FlatGeobufFormat.ColumnUInt => BinaryPrimitives.ReadUInt32LittleEndian(Take(bytes, ref position, 4)),
                FlatGeobufFormat.ColumnLong => BinaryPrimitives.ReadInt64LittleEndian(Take(bytes, ref position, 8)),
                FlatGeobufFormat.ColumnULong => BinaryPrimitives.ReadUInt64LittleEndian(Take(bytes, ref position, 8)),
                FlatGeobufFormat.ColumnFloat => BinaryPrimitives.ReadSingleLittleEndian(Take(bytes, ref position, 4)),
                FlatGeobufFormat.ColumnDouble => BinaryPrimitives.ReadDoubleLittleEndian(Take(bytes, ref position, 8)),
                FlatGeobufFormat.ColumnString => Encoding.UTF8.GetString(TakeSized(bytes, ref position)),
                FlatGeobufFormat.ColumnJson => ParseJson(Encoding.UTF8.GetString(TakeSized(bytes, ref position))),
                FlatGeobufFormat.ColumnDateTime => ParseDateTime(Encoding.UTF8.GetString(TakeSized(bytes, ref position))),
                FlatGeobufFormat.ColumnBinary => TakeSized(bytes, ref position).ToArray(),
                _ => throw new FormatException($"The type {column.Type} of the column '{column.Name}' of the FlatGeobuf data is not valid."),
            };
        }

        return properties;

        static ReadOnlySpan<byte> TakeSized(ReadOnlySpan<byte> bytes, ref int position)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(Take(bytes, ref position, 4));
            if (length > bytes.Length - position)
                throw new FormatException("A property of the FlatGeobuf data is truncated.");

            return Take(bytes, ref position, (int)length);
        }

        static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> bytes, ref int position, int length)
        {
            if (length > bytes.Length - position)
                throw new FormatException("A property of the FlatGeobuf data is truncated.");

            var result = bytes.Slice(position, length);
            position += length;
            return result;
        }
    }

    private static object ParseJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static object ParseDateTime(string text)
    {
        if (IsoDateTime.TryParse(text, out var value))
            return value;

        return text;
    }

    private static GeoGeometry? ReadGeometry(FlatBufferTable table, byte type, FlatGeobufDimensions dimensions, int depth)
    {
        if (depth > MaxDepth)
            throw new FormatException("The geometries of the FlatGeobuf data are nested too deeply.");

        if (type == FlatGeobufFormat.GeometryUnknown || table.Has(FlatGeobufFormat.GeometryType))
        {
            type = table.GetByte(FlatGeobufFormat.GeometryType, type);
        }

        switch (type)
        {
            case FlatGeobufFormat.GeometryPoint:
                var point = ReadPositions(table, dimensions);
                return point.Length == 0 ? null : new GeoPoint(point[0]);

            case FlatGeobufFormat.GeometryMultiPoint:
                return new GeoMultiPoint(ReadPositions(table, dimensions));

            case FlatGeobufFormat.GeometryLineString:
                return GeoLineString.FromOwnedArray(ReadPositions(table, dimensions));

            case FlatGeobufFormat.GeometryMultiLineString:
                if (table.Has(FlatGeobufFormat.GeometryParts))
                    return new GeoMultiLineString(ReadParts(table, FlatGeobufFormat.GeometryLineString, dimensions, depth).Cast<GeoLineString>());

                return new GeoMultiLineString(Split(table, dimensions).Select(GeoLineString.FromOwnedArray));

            case FlatGeobufFormat.GeometryPolygon:
                return GeoPolygon.FromOwnedArrays(Split(table, dimensions));

            case FlatGeobufFormat.GeometryMultiPolygon:
                return new GeoMultiPolygon(ReadParts(table, FlatGeobufFormat.GeometryPolygon, dimensions, depth).Cast<GeoPolygon>());

            case FlatGeobufFormat.GeometryCollection:
                return new GeoGeometryCollection(ReadParts(table, FlatGeobufFormat.GeometryUnknown, dimensions, depth));

            default:
                throw new FormatException($"The geometry type {type} of the FlatGeobuf data is not supported: only points, lines, polygons, their multi-geometries and collections are.");
        }
    }

    private static List<GeoGeometry> ReadParts(FlatBufferTable table, byte partType, FlatGeobufDimensions dimensions, int depth)
    {
        var parts = new List<GeoGeometry>();
        foreach (var part in table.GetTableVector(FlatGeobufFormat.GeometryParts))
        {
            var geometry = ReadGeometry(part, partType, dimensions, depth + 1);
            var isExpected = partType switch
            {
                FlatGeobufFormat.GeometryLineString => geometry is GeoLineString,
                FlatGeobufFormat.GeometryPolygon => geometry is GeoPolygon,
                _ => true,
            };

            if (!isExpected)
                throw new FormatException("A part of a multi-geometry of the FlatGeobuf data does not have the type of the multi-geometry.");

            if (geometry is not null)
            {
                parts.Add(geometry);
            }
        }

        return parts;
    }

    private static GeoPosition[] ReadPositions(FlatBufferTable table, FlatGeobufDimensions dimensions)
    {
        var coordinates = new Coordinates(table, dimensions);
        return coordinates.Read(0, coordinates.Count);
    }

    /// <summary>Splits the positions of a geometry at the ends of its parts: the lines of a multi-line or the rings of a polygon.</summary>
    private static GeoPosition[][] Split(FlatBufferTable table, FlatGeobufDimensions dimensions)
    {
        // The positions of each part are read from the buffer: no array of all the positions to cut
        var coordinates = new Coordinates(table, dimensions);
        var ends = table.GetVectorBytes(FlatGeobufFormat.GeometryEnds, 4, out var endCount);
        if (endCount == 0)
            return coordinates.Count == 0 ? [] : [coordinates.Read(0, coordinates.Count)];

        var parts = new GeoPosition[endCount][];
        var start = 0;
        for (var i = 0; i < endCount; i++)
        {
            var end = BinaryPrimitives.ReadUInt32LittleEndian(ends[(4 * i)..]);
            if (end < start || end > coordinates.Count)
                throw new FormatException("The ends of the parts of a geometry of the FlatGeobuf data are not valid.");

            parts[i] = coordinates.Read(start, (int)end);
            start = (int)end;
        }

        return parts;
    }

    /// <summary>The coordinates of a geometry, as little-endian doubles in the buffer, checked to have the same number of positions.</summary>
    private readonly ref struct Coordinates
    {
        private readonly ReadOnlySpan<byte> _xy;
        private readonly ReadOnlySpan<byte> _z;
        private readonly ReadOnlySpan<byte> _m;

        public Coordinates(FlatBufferTable table, FlatGeobufDimensions dimensions)
        {
            _xy = table.GetVectorBytes(FlatGeobufFormat.GeometryXY, 8, out var xyCount);
            if ((xyCount & 1) != 0)
                throw new FormatException("The coordinates of a geometry of the FlatGeobuf data are not pairs.");

            Count = xyCount / 2;
            var zCount = 0;
            _z = dimensions.HasZ ? table.GetVectorBytes(FlatGeobufFormat.GeometryZ, 8, out zCount) : default;
            if (zCount != 0 && zCount != Count)
                throw new FormatException("A geometry of the FlatGeobuf data does not have an altitude for each position.");

            var mCount = 0;
            _m = dimensions.HasM ? table.GetVectorBytes(FlatGeobufFormat.GeometryM, 8, out mCount) : default;
            if (mCount != 0 && mCount != Count)
                throw new FormatException("A geometry of the FlatGeobuf data does not have a measure for each position.");
        }

        public int Count { get; }

        public GeoPosition[] Read(int start, int end)
        {
            var positions = new GeoPosition[end - start];
            for (var i = start; i < end; i++)
            {
                var x = BinaryPrimitives.ReadDoubleLittleEndian(_xy[(16 * i)..]);
                var y = BinaryPrimitives.ReadDoubleLittleEndian(_xy[((16 * i) + 8)..]);
                double? z = _z.IsEmpty ? null : BinaryPrimitives.ReadDoubleLittleEndian(_z[(8 * i)..]);
                if (_m.IsEmpty)
                {
                    positions[i - start] = new GeoPosition(x, y, z);
                }
                else
                {
                    var m = BinaryPrimitives.ReadDoubleLittleEndian(_m[(8 * i)..]);
                    positions[i - start] = new GeoPosition(x, y, z) { Measure = double.IsNaN(m) ? null : m };
                }
            }

            return positions;
        }
    }

    internal readonly record struct Column(string Name, byte Type);

    /// <summary>The header of FlatGeobuf data: what the reader needs to read the features.</summary>
    internal sealed record Header(string? Name, byte GeometryType, FlatGeobufDimensions Dimensions, Column[] Columns, ulong FeatureCount, ushort IndexNodeSize)
    {
        /// <summary>Gets a value that indicates whether the spatial index follows the header.</summary>
        public bool HasIndex => IndexNodeSize > 0 && FeatureCount > 0;
    }
}
