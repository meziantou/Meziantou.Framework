using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Geo;
using Meziantou.Framework.Geo.Fuzz;
using Meziantou.Framework.Geo.Internals;
using Meziantou.Framework.Geo.Internals.Parquet;
using Meziantou.Framework.Geo.Tests;
using static Meziantou.Framework.GeoPackageFuzz.GeoFeatureDescriber;

namespace Meziantou.Framework.GeoParquetFuzz;

/// <summary>
/// The GeoParquet reader rejects an invalid file with a <see cref="FormatException"/>, or a <see cref="NotSupportedException"/>
/// for a feature it does not support, and never throws anything else. The streaming reader returns the features of the
/// reader of the whole file. The decoders of the Parquet format return what they are asked for, or reject invalid data.
/// </summary>
public static class GeoParquetFuzzTargets
{
    private const string TestDataPrefix = "TestData/";

    // The decompressed pages of the codec target are at most 1 MB
    private const int MaxDecompressedLength = 1 << 20;

    // A few bytes can declare a billion rows, or share a long value between many rows: the targets stop reading such files
    private const int MaxFeatureCount = 10_000;
    private const long MaxValuesLength = 32L * 1024 * 1024;

    private static readonly byte[][] ParquetTokens =
    FuzzDictionary.Binary([
        "PAR1", "PARE", "geo", "\"primary_column\"", "\"columns\"", "\"encoding\"", "\"WKB\"", "\"covering\"", "\"bbox\"", "\"xmin\"", "\"edges\"", "\"planar\"", "\"spherical\"", "geometry",
        "\u0015", "\u0016", "\u0018", "\u0019", "\u001C", "&", "\u0000", "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "\u0006", "\u0007", "\u0008",
        "ÿÿÿÿ\u000F", "\u0080\u0080\u0080\u0080\u0010", "\u0001\u0001\u0000\u0000\u0000", "\u0000\u0000\u0000\u0000\u0000\u0000ø\u007F",
    ]);

    /// <summary>
    /// <c>options, west, south, east, north, data</c>: a GeoParquet file. The readers reject an invalid file with a
    /// <see cref="FormatException"/>, or a <see cref="NotSupportedException"/> for a feature they do not support, and never
    /// throw anything else. <see cref="GeoParquet.ReadFeaturesAsync(Stream, GeoParquetReaderOptions?, CancellationToken)"/>
    /// returns the features of <see cref="GeoParquet.ReadAsync(Stream, GeoParquetReaderOptions?, CancellationToken)"/> from a
    /// stream whose reads return at most <c>1 + options % 64</c> bytes. With a box (bit 7 of <c>options</c>), the features
    /// are some of the features whose bounds intersect the box, in order: the statistics of a row group can skip it, and a
    /// read that skips a row group may succeed where a read of the whole file fails. The box crosses the antimeridian with
    /// bit 6 of <c>options</c>. A file with more than <see cref="MaxFeatureCount"/> rows, or that shares long values between
    /// its rows, is only read partially.
    /// </summary>
    [FuzzTarget("geo-geoparquet", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetGeoParquetSeeds))]
    [FuzzDictionary(nameof(ParquetTokens))]
    internal static void GeoParquetTarget(byte options, ReadOnlySpan<byte> data)
    {
        var box = ReadBox(ref data);
        if ((options & 0x40) is not 0)
        {
            box = new GeoBounds(box.East, box.South, box.West, box.North);
        }

        var bytes = data.ToArray();
        if (!TryReadAllGeoParquet(() => GeoParquet.ReadFeaturesAsync(new ShortReadStream(bytes, 1 + (options % 64), canSeek: true)), out var actual, out var error))
            return;

        var expected = ReadGeoParquet(() => Wait(GeoParquet.ReadAsync(new MemoryStream(bytes, writable: false))), out var expectedError);
        if (expected is not null)
        {
            expected.Name = null;
        }

        FuzzAssert.Equal(expectedError?.GetType(), error?.GetType(), $"GeoParquet.ReadAsync and GeoParquet.ReadFeaturesAsync disagree on whether the file is valid: {expectedError?.Message} / {error?.Message}");
        if (expected is not null)
        {
            FuzzAssert.True(bytes.AsSpan().StartsWith("PAR1"u8), "The reader accepts a file that does not start with 'PAR1'");
            Exercise(expected);
            FuzzAssert.Equal(Describe(expected), Describe(actual), "GeoParquet.ReadFeaturesAsync returns other features than GeoParquet.ReadAsync");
        }

        // A read of an invalid file stops at the first error, which a read with a box can skip: the rows after it are not
        // counted yet
        if ((options & 0x80) is 0 || (expected is null && !HasFewRows(bytes)))
            return;

        var isComplete = TryReadAllGeoParquet(() => GeoParquet.ReadFeaturesAsync(new MemoryStream(bytes, writable: false), new GeoParquetReaderOptions { Bounds = box }), out var bounded, out var boundedError);
        if (expected is null)
            return;

        FuzzAssert.True(isComplete, "A read with a box returns more features than a read of the whole file");
        if (GetEdgeType(bytes) is not { } edgeType)
        {
            FuzzAssert.True(boundedError is FormatException && bounded.Count is 0, "A read with a box succeeds where the edges of the geometries are not known");
            return;
        }

        FuzzAssert.True(boundedError is null, $"A read with a box fails where a read of the whole file succeeds: {boundedError?.Message}");
        var filtered = expected.Where(feature => feature.Geometry is { } geometry && GetExpectedBounds(geometry, edgeType) is { } bounds && box.Intersects(bounds)).Select(feature => Describe([feature])).ToList();
        var next = 0;
        foreach (var feature in bounded.Select(feature => Describe([feature])))
        {
            while (next < filtered.Count && filtered[next] != feature)
            {
                next++;
            }

            FuzzAssert.True(next < filtered.Count, "A read with a box returns a feature that does not intersect the box, or out of order");
            next++;
        }
    }

    /// <summary>
    /// <c>options, west, south, east, north, rows</c>: a file whose statistics are the ones of its geometries, with a FLOAT
    /// (bit 0 of <c>options</c>) or a DOUBLE bbox covering. A row is 4 bytes: its kind, a longitude, a latitude and a
    /// width. A read with a box returns exactly the features whose bounds intersect it, with and without statistics. The box
    /// crosses the antimeridian with bit 1 of <c>options</c>, and the edges are spherical with bit 2.
    /// </summary>
    [FuzzTarget("geo-geoparquet-bounds", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetGeoParquetBoundsSeeds))]
    internal static void GeoParquetBoundsTarget(byte options, ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return;

        // The longitudes are multiples of 1.5 degrees up to 190: 180 is a common one, and the ones past it are not on the globe
        var longitudes = (ToLongitude(data[0]), ToLongitude(data[2]));
        var isWrapped = (options & 2) is not 0;
        var west = isWrapped ? Math.Max(longitudes.Item1, longitudes.Item2) : Math.Min(longitudes.Item1, longitudes.Item2);
        var east = isWrapped ? Math.Min(longitudes.Item1, longitudes.Item2) : Math.Max(longitudes.Item1, longitudes.Item2);
        var box = new GeoBounds(west, Math.Min(ToLatitude(data[1]), ToLatitude(data[3])), east, Math.Max(ToLatitude(data[1]), ToLatitude(data[3])));
        data = data[4..];
        var rowGroups = new List<List<(GeoGeometry Geometry, GeoBounds Bbox)>> { new() };
        for (; data.Length >= 4; data = data[4..])
        {
            // Bit 7 of the kind starts a row group
            if ((data[0] & 0x80) is not 0 && rowGroups[^1].Count > 0)
            {
                rowGroups.Add([]);
            }

            rowGroups[^1].Add(CreateRow(data[0] & 0x7F, data[1], ToLatitude(data[2]), data[3]));
        }

        if (rowGroups[^1].Count is 0)
            return;

        var isFloat = (options & 1) is not 0;
        var edgeType = (options & 4) is not 0 ? GeoEdgeType.Geodesic : GeoEdgeType.Planar;
        if (edgeType is GeoEdgeType.Geodesic)
        {
            rowGroups = [.. rowGroups.Select(rows => rows.Select(row => (row.Geometry, GetExpectedBounds(row.Geometry, edgeType)!.Value)).ToList())];
        }

        var expected = rowGroups.SelectMany(rows => rows)
            .Select((row, index) => (row.Geometry, Id: index))
            .Where(row => box.Intersects(GetExpectedBounds(row.Geometry, edgeType)!.Value))
            .Select(row => row.Id)
            .ToArray();
        foreach (var withStatistics in new[] { true, false })
        {
            var file = ParquetFileBuilder.WithCovering(rowGroups, isFloat, withStatistics, edgeType is GeoEdgeType.Geodesic ? "spherical" : null);
            var features = Wait(GeoParquet.ReadAsync(new MemoryStream(file, writable: false), new GeoParquetReaderOptions { Bounds = box }));
            FuzzAssert.True(expected.SequenceEqual(features.Select(feature => (int)feature.Properties["id"]!)), $"A read with the box {box} {(withStatistics ? "with" : "without")} statistics does not return the features that intersect it");
        }

        static double ToLongitude(byte value) => ((sbyte)value * 1.5) + ((sbyte)value % 7 is 0 ? 0 : 0.1);

        static double ToLatitude(byte value) => (sbyte)value / 127d * 90;

        static (GeoGeometry Geometry, GeoBounds Bbox) CreateRow(int kind, byte longitude, double latitude, byte width)
        {
            var start = ToLongitude(longitude);
            if (kind % 4 is 3)
            {
                // On both sides of the antimeridian: the bbox is narrower than 180 degrees
                var (west, east) = (180 - (longitude % 90), -180 + (width % 90));
                return (new GeoMultiPoint([new(west, latitude), new(180, latitude), new(-180, latitude), new(east, latitude)]), new GeoBounds(west, latitude, east, latitude));
            }

            if (kind % 4 is 0)
                return (new GeoPoint(new(start, latitude)), new GeoBounds(start, latitude, start, latitude));

            var end = start + (width / 4d);
            return (new GeoLineString([new(start, latitude), new(end, latitude)]), new GeoBounds(start, latitude, end, latitude));
        }
    }

    /// <summary>
    /// <c>codec, length (3 bytes, little-endian), data</c>: a compressed page and its decompressed length. The decompressors
    /// reject invalid data with a <see cref="FormatException"/>, and return exactly the declared length. GZIP, Brotli and
    /// Zstandard give the bytes that .NET decompresses. The Zstandard decoder of the library, shared with
    /// Meziantou.Framework.Imaging, gives them too. The data, framed as a Hadoop LZ4 block of several chunks of literals, is
    /// decompressed to itself.
    /// </summary>
    [FuzzTarget("geo-parquet-compression")]
    [FuzzSeedSource(nameof(GetParquetCompressionSeeds))]
    [FuzzDictionary(nameof(ParquetTokens))]
    internal static void ParquetCompressionTarget(byte codecIndex, byte lengthByte1, byte lengthByte2, byte lengthByte3, ReadOnlySpan<byte> data)
    {
        int[] codecs = [ParquetCompression.Uncompressed, ParquetCompression.Snappy, ParquetCompression.Gzip, ParquetCompression.Brotli, ParquetCompression.Lz4Hadoop, ParquetCompression.Zstd, ParquetCompression.Lz4Raw];
        var codec = FuzzReader.Pick(codecs, codecIndex);
        var length = (lengthByte1 | (lengthByte2 << 8) | (lengthByte3 << 16)) % (MaxDecompressedLength + 1);
        var input = data.ToArray();
        if (codec == ParquetCompression.Zstd)
        {
            CheckZstdDecoder(input, length);
        }

        if (codec == ParquetCompression.Lz4Hadoop)
        {
            CheckLz4Chunks(input, 1 + (length % 14));
        }

        byte[] output;
        try
        {
            output = ParquetCompression.Decompress(codec, input, 0, input.Length, length);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            return;
        }

        FuzzAssert.Equal(length, output.Length, "The decompressed page does not have the declared length");
        var reference = codec switch
        {
            ParquetCompression.Gzip => Decompress(input, stream => new GZipStream(stream, CompressionMode.Decompress)),
            ParquetCompression.Brotli => Decompress(input, stream => new BrotliStream(stream, CompressionMode.Decompress)),
#if NET11_0_OR_GREATER
            ParquetCompression.Zstd => Decompress(input, stream => new ZstandardStream(stream, CompressionMode.Decompress)),
#endif
            _ => null,
        };

        if (reference is not null)
        {
            // .NET decompresses the whole data; the page is its beginning
            FuzzAssert.True(reference.AsSpan().StartsWith(output), "The decompressed page is not what .NET decompresses");
        }

        static void CheckLz4Chunks(byte[] input, int chunkLength)
        {
            var framed = new List<byte>();
            AddLength(framed, input.Length);
            foreach (var chunk in input.Chunk(chunkLength))
            {
                AddLength(framed, chunk.Length + 1);
                framed.Add((byte)(chunk.Length << 4));
                framed.AddRange(chunk);
            }

            var output = ParquetCompression.Decompress(ParquetCompression.Lz4Hadoop, [.. framed], 0, framed.Count, input.Length);
            FuzzAssert.True(input.AsSpan().SequenceEqual(output), "The chunks of a Hadoop LZ4 block are not decompressed to their literals");

            static void AddLength(List<byte> data, int value)
            {
                var buffer = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(buffer, value);
                data.AddRange(buffer);
            }
        }

        static void CheckZstdDecoder(byte[] input, int length)
        {
            var output = new byte[length];
            try
            {
                new ZstdDecoder().Decompress(input, output);
            }
            catch (InvalidDataException)
            {
                return;
            }

#if NET11_0_OR_GREATER
            // .NET may reject data the decoder accepts, such as a frame whose window is larger than its limit
            var reference = Decompress(input, stream => new ZstandardStream(stream, CompressionMode.Decompress));
            if (reference is not null)
            {
                FuzzAssert.True(reference.AsSpan().SequenceEqual(output), "The Zstandard decoder does not give what .NET decompresses");
            }
#endif
        }

        // The reference decompression, or null when .NET rejects the data: the decoder stops at the declared length, so it
        // may accept data that .NET rejects after it, such as a second GZIP member that is not valid
        static byte[]? Decompress(byte[] input, Func<Stream, Stream> create)
        {
            try
            {
                using var source = new MemoryStream(input);
                using var decompressor = create(source);
                using var copy = new MemoryStream();
                decompressor.CopyTo(copy);
                return copy.ToArray();
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// <c>kind, parameters, data</c>: the integer encodings of Parquet (the RLE/bit-packing hybrid, the deprecated
    /// BIT_PACKED encoding, DELTA_BINARY_PACKED) and the Thrift metadata (the footer and a page header). They reject invalid
    /// data with a <see cref="FormatException"/>, and the values fit in their bit width. Skipping or counting values moves the
    /// readers as reading them does.
    /// </summary>
    [FuzzTarget("geo-parquet-encodings", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetParquetEncodingsSeeds))]
    [FuzzDictionary(nameof(ParquetTokens))]
    internal static void ParquetEncodingsTarget(byte kindByte, byte bitWidthByte, byte countByte1, byte countByte2, ReadOnlySpan<byte> data)
    {
        var kind = kindByte % 5;
        var bitWidth = bitWidthByte % 33;
        var count = countByte1 | (countByte2 << 8);
        try
        {
            switch (kind)
            {
                case 0:
                    CheckRuns(new ParquetRunReader(data.ToArray(), bitWidth), bitWidth, count);
                    break;

                case 1:
                    var packed = ParquetRunReader.CreateBitPacked(data.ToArray(), Math.Min(bitWidth, 31), count, out var length);
                    FuzzAssert.True(length <= data.Length, "The BIT_PACKED reader reads more data than it has");
                    CheckRuns(packed, Math.Min(bitWidth, 31), count);
                    break;

                case 2:
                    var deltas = new ParquetDeltaReader(data.ToArray(), count);
                    FuzzAssert.True(deltas.Count <= count, "The DELTA_BINARY_PACKED reader has more values than the page");
                    var deltaLength = deltas.GetEncodedLength();
                    FuzzAssert.True(deltaLength <= data.Length, "The DELTA_BINARY_PACKED reader reads more data than it has");

                    // The length is known, so the headers of all the blocks are valid, and the data has all the values
                    for (var i = 0; i < deltas.Count; i++)
                    {
                        try
                        {
                            deltas.Read();
                        }
                        catch (FormatException ex)
                        {
                            FuzzAssert.Fail("A value of a DELTA_BINARY_PACKED page of a valid length is not valid: " + ex.Message);
                        }
                    }

                    FuzzAssert.Equal(deltaLength, deltas.GetEncodedLength(), "The length of a DELTA_BINARY_PACKED page depends on the values read");
                    break;

                case 3:
                    ParquetMetadata.ReadFileMetadata(data);
                    break;

                default:
                    ParquetMetadata.ReadPageHeader(data, out var headerLength);
                    FuzzAssert.True(headerLength <= data.Length, "The page header reader reads more data than it has");
                    break;
            }
        }
        catch (FormatException)
        {
        }

        static void CheckRuns(ParquetRunReader reader, int bitWidth, int count)
        {
            var skipped = reader.Clone();
            var counted = reader.Clone();
            var values = new int[count];
            for (var i = 0; i < count; i++)
            {
                values[i] = reader.Read();
                FuzzAssert.True(bitWidth is 32 || (uint)values[i] < 1u << bitWidth, "A decoded value does not fit in its bit width");
            }

            if (count is 0)
                return;

            var half = count / 2;
            skipped.Skip(half);
            FuzzAssert.Equal(values[half], skipped.Read(), "The value after skipped values is not the one of a reader that reads them");
            FuzzAssert.Equal(values.AsSpan(0, half).Count(values[0]), counted.CountEqual(half, values[0]), "The number of values equal to the first one is not the one of the values read");
            FuzzAssert.Equal(values[half], counted.Read(), "The value after counted values is not the one of a reader that reads them");
        }
    }

    /// <summary>
    /// <c>value (8 bytes, little-endian)</c>: a timestamp in nanoseconds is the tick that contains it, rounded down also
    /// before the epoch, and the first two bytes, as a FLOAT16, keep their bits. A time in microseconds is the same time, or
    /// is out of the day. The bytes after the first one, as a decimal whose scale is this byte, are the nearest double.
    /// </summary>
    [FuzzTarget("geo-parquet-values")]
    [FuzzSeedSource(nameof(GetParquetValuesSeeds))]
    internal static void ParquetValuesTarget(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
            return;

        var timestampColumn = CreateColumn(new ParquetMetadata.LogicalType { Kind = ParquetMetadata.LogicalType.Timestamp, TimeUnit = ParquetMetadata.LogicalType.Nanos }, ParquetColumn.Int64, 0);
        var nanoseconds = BinaryPrimitives.ReadInt64LittleEndian(data);
        var timestamp = (DateTime)timestampColumn.FromInt64(nanoseconds);
        var start = (BigInteger)(timestamp - DateTime.UnixEpoch).Ticks * 100;
        FuzzAssert.True(nanoseconds >= start && nanoseconds < start + 100, "A timestamp is not the tick that contains its nanoseconds");

        var halfColumn = CreateColumn(new ParquetMetadata.LogicalType { Kind = ParquetMetadata.LogicalType.Float16 }, ParquetColumn.FixedLenByteArray, 2);
        var half = (Half)halfColumn.FromBytes(data[..2]);
        FuzzAssert.Equal(BinaryPrimitives.ReadInt16LittleEndian(data), BitConverter.HalfToInt16Bits(half), "A FLOAT16 does not keep its bits");

        CheckTime(nanoseconds);
        CheckDecimal(data[0] % 80, data.Slice(1, Math.Min(data.Length - 1, 24)));

        static void CheckTime(long microseconds)
        {
            var column = CreateColumn(new ParquetMetadata.LogicalType { Kind = ParquetMetadata.LogicalType.Time, TimeUnit = ParquetMetadata.LogicalType.Micros }, ParquetColumn.Int64, 0);
            var isValid = microseconds is >= 0 and < 86_400_000_000;
            try
            {
                var time = (TimeOnly)column.FromInt64(microseconds);
                FuzzAssert.True(isValid && time.Ticks == microseconds * 10, "A time in microseconds is another time");
            }
            catch (FormatException)
            {
                FuzzAssert.False(isValid, "A time of the day is rejected");
            }
        }

        static void CheckDecimal(int scale, ReadOnlySpan<byte> bytes)
        {
            var column = CreateColumn(new ParquetMetadata.LogicalType { Kind = ParquetMetadata.LogicalType.Decimal, Scale = scale }, ParquetColumn.ByteArray, 0);
            var unscaled = new BigInteger(bytes, isUnsigned: false, isBigEndian: true);
            var value = column.FromBytes(bytes);
            if (value is decimal exact)
            {
                FuzzAssert.Equal((BigInteger)(exact.Scale is 0 ? exact : new decimal(decimal.GetBits(exact)[0], decimal.GetBits(exact)[1], decimal.GetBits(exact)[2], exact < 0, 0)), unscaled, "A decimal does not have its unscaled value");
                FuzzAssert.Equal(scale, (int)exact.Scale, "A decimal does not have its scale");
                return;
            }

            // The distances to the unscaled value, multiplied by 2^1074 so that they are integers
            var result = (double)value;
            var distance = GetDistance(result);
            FuzzAssert.True(distance <= GetDistance(double.BitIncrement(result)) && distance <= GetDistance(double.BitDecrement(result)), "A decimal is not the nearest double");

            BigInteger GetDistance(double candidate)
            {
                var bits = BitConverter.DoubleToInt64Bits(candidate);
                var exponent = (int)((bits >> 52) & 0x7FF);
                var mantissa = (bits & 0xF_FFFF_FFFF_FFFF) | (exponent is 0 ? 0 : 1L << 52);
                var scaled = (BigInteger)(bits < 0 ? -mantissa : mantissa) << (Math.Max(exponent, 1) - 1);
                return BigInteger.Abs((scaled * BigInteger.Pow(10, scale)) - (unscaled << 1074));
            }
        }

        static ParquetColumn CreateColumn(ParquetMetadata.LogicalType logicalType, int type, int length) =>
            new(["value"], new ParquetMetadata.SchemaElement { Name = "value", Type = type, TypeLength = length, LogicalType = logicalType }, maxDefinitionLevel: 0, maxRepetitionLevel: 0);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetParquetValuesSeeds()
    {
        foreach (var value in new[] { 0L, 1, 99, 100, -1, -99, -100, -101, 0x3800, 0x8000, 0x7C00, 0xFC00, 0x7E00, long.MinValue, long.MaxValue })
        {
            var data = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(data, value);
            yield return (value.ToString(CultureInfo.InvariantCulture), data);
        }
    }

    private static GeoFeatureCollection? ReadGeoParquet(Func<GeoFeatureCollection> read, out Exception? error)
    {
        try
        {
            error = null;
            return read();
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            error = ex;
            return null;
        }
    }

    // The edges of the primary geometry column of a file that can be read, or null when a read with a box rejects them
    private static GeoEdgeType? GetEdgeType(byte[] data)
    {
        var file = Wait(ParquetFile.OpenAsync(new MemoryStream(data, writable: false), CancellationToken.None).AsTask());
        try
        {
            return GeoParquetMetadata.Read(file.KeyValueMetadata, geometryColumn: null, readEdges: true).EdgeType;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // There is no great-circle arc to a position that is not on the globe
    private static GeoBounds? GetExpectedBounds(GeoGeometry geometry, GeoEdgeType edgeType) =>
        geometry.GetBounds(geometry.GetPositions().All(position => double.IsFinite(position.Longitude) && Math.Abs(position.Latitude) <= 90) ? edgeType : GeoEdgeType.Planar);

    private static bool HasFewRows(byte[] data)
    {
        try
        {
            var file = Wait(ParquetFile.OpenAsync(new MemoryStream(data, writable: false), CancellationToken.None).AsTask());
            return Enumerable.Range(0, file.RowGroupCount).Sum(rowGroup => (long)file.GetRowCount(rowGroup)) <= MaxFeatureCount;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or OverflowException)
        {
            return false;
        }
    }

    // Returns false for a file that has too many features, or too much data, to read it several times
    private static bool TryReadAllGeoParquet(Func<IAsyncEnumerable<GeoFeature>> read, out List<GeoFeature> features, out Exception? error)
    {
        features = [];
        error = null;
        var valuesLength = 0L;
        var enumerator = read().GetAsyncEnumerator();
        try
        {
            while (Wait(enumerator.MoveNextAsync().AsTask()))
            {
                var feature = enumerator.Current;
                features.Add(feature);
                valuesLength += (feature.Geometry?.GetPositions().LongCount() ?? 0) * 16;
                valuesLength += feature.Properties.Values.Sum(value => value switch
                {
                    byte[] bytes => bytes.LongLength,
                    string text => text.Length,
                    _ => 8L,
                });

                if (features.Count > MaxFeatureCount || valuesLength > MaxValuesLength)
                    return false;
            }
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            error = ex;
        }
        finally
        {
            enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return true;
    }

    // The streams complete synchronously
    private static T Wait<T>(Task<T> task)
    {
        FuzzAssert.True(task.IsCompleted, "A reader did not complete synchronously on a stream that completes synchronously");
        return task.GetAwaiter().GetResult();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGeoParquetBoundsSeeds()
    {
        // The box from 172.5 to 180, and points on both sides of the antimeridian
        yield return ("antimeridian", [0, 115, 0xF0, 120, 0x10, 0, 0x88, 0, 0, 0, 115, 0, 0, 0x80, 0, 0, 0]);
        // A geometry across the antimeridian that the other rows hide from the statistics
        yield return ("hidden", [0, 118, 0xF0, 119, 0x10, 3, 10, 0, 10, 1, 0x8C, 0, 12, 1, 115, 0, 12]);
        yield return ("hidden-float", [1, 118, 0xF0, 119, 0x10, 3, 10, 0, 10, 1, 0x8C, 0, 12, 1, 115, 0, 12]);
        yield return ("wrapped-box", [2, 100, 0x81, 0x90, 0x7F, 0, 0, 0, 0, 0x81, 110, 10, 40, 0x81, 0x91, 10, 40, 0x80, 1, 2, 3]);
        // Spherical edges: a line at the latitude 60.2 that goes up to 64.1, with a box from 63.8 to the pole, and one from 63.1 to 63.8
        yield return ("spherical-pole", [4, 20, 90, 40, 127, 1, 10, 85, 255]);
        yield return ("spherical-arc", [4, 30, 89, 33, 90, 1, 10, 85, 255, 0x81, 10, 0, 255, 0, 31, 90, 0]);
        // A line from 165.1 to 225.1, which crosses the antimeridian, and one out of the globe, with a box on the other side
        yield return ("spherical-antimeridian", [5, 0x88, 0xF0, 0x90, 0x10, 1, 110, 0, 240, 0x81, 110, 0x80, 240, 3, 10, 0, 10]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGeoParquetSeeds()
    {
        foreach (var (name, data) in GetTestFiles())
        {
            yield return (name, [255, 0x80, 0x80, 0x7F, 0x7F, .. data]);
            yield return (name + "-bounded", [0x80 | 6, 0xE2, 0, 0xE7, 10, .. data]);
        }

        // A box that only the great-circle edges enter, one across the antimeridian, and one that only the planar edges enter
        var spherical = ParquetFileBuilder.SphericalEdges(withStatistics: false);
        yield return ("spherical-arc", [0x80 | 6, 0xFF, 66, 1, 70, .. spherical]);
        yield return ("spherical-antimeridian", [0xC0 | 6, 0x81, 0xFF, 0x7F, 1, .. spherical]);
        yield return ("spherical-greenwich", [0x80 | 6, 0xFF, 0xFF, 1, 1, .. spherical]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetParquetCompressionSeeds()
    {
        byte[] text = [.. "GeoParquet GeoParquet GeoParquet, a columnar format of features"u8];
        yield return ("uncompressed", [0, (byte)text.Length, 0, 0, .. text]);
        // A literal, a copy of 8 bytes at offset 4, and a literal: "abcdabcdabcdwxyz"
        yield return ("snappy", [1, 16, 0, 0, 16, 0x0C, .. "abcd"u8, 0x11, 4, 0x0C, .. "wxyz"u8]);
        yield return ("gzip", [2, (byte)text.Length, 0, 0, .. Compress(text, stream => new GZipStream(stream, CompressionLevel.Optimal))]);
        yield return ("brotli", [3, (byte)text.Length, 0, 0, .. Compress(text, stream => new BrotliStream(stream, CompressionLevel.Optimal))]);
        // A sequence of 3 literals and a match of 5 bytes at offset 3, then the last literals: "abcabcabxyz"
        yield return ("lz4-hadoop", [4, 11, 0, 0, 0, 0, 0, 11, 0, 0, 0, 10, 0x31, .. "abc"u8, 3, 0, 0x30, .. "xyz"u8]);
        // Two chunks in a block: "ABCDEF"
        yield return ("lz4-hadoop-chunks", [4, 6, 0, 0, 0, 0, 0, 6, 0, 0, 0, 4, 0x30, .. "ABC"u8, 0, 0, 0, 4, 0x30, .. "DEF"u8]);
        yield return ("lz4-raw", [6, 11, 0, 0, 0x31, .. "abc"u8, 3, 0, 0x30, .. "xyz"u8]);
        // The text compressed by the zstd tool (-19 --check): Huffman literals, sequences and the checksum of the frame
        yield return ("zstd-checksum", [5, (byte)text.Length, 0, 0, .. Convert.FromHexString("28b52ffd243f650100a202090ed0e79248cadd944c88293007a25be797e853c98aae33eab954121b7541f169cec21e020100fe8a177724fc37")]);
        // 300 zeros compressed by the zstd tool: an RLE literal and a long match
        yield return ("zstd-zeros", [5, 44, 1, 0, .. Convert.FromHexString("28b52ffd602c004d00001000000100272ac002")]);
#if NET11_0_OR_GREATER
        yield return ("zstd", [5, (byte)text.Length, 0, 0, .. Compress(text, stream => new ZstandardStream(stream, CompressionLevel.Optimal))]);
#endif

        static byte[] Compress(byte[] data, Func<Stream, Stream> create)
        {
            using var output = new MemoryStream();
            using (var compressor = create(output))
            {
                compressor.Write(data);
            }

            return output.ToArray();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetParquetEncodingsSeeds()
    {
        // An RLE run of 5 then 8 bit-packed values, BIT_PACKED, and DELTA_BINARY_PACKED: block of 128, 4 miniblocks, 5 values
        yield return ("rle-hybrid", [0, 3, 13, 0, 0x0A, 5, 0x03, 0x88, 0xC6, 0xFA]);
        yield return ("rle-hybrid-zero-bit", [0, 0, 8, 0, 0x03]);
        yield return ("bit-packed", [1, 3, 8, 0, 0x05, 0x39, 0x77]);
        yield return ("delta", [2, 0, 5, 0, 0x80, 0x01, 0x04, 0x05, 0x02, 0x02, 0x01, 0x00, 0x00, 0x00, 0x0B, 0x00, 0x00, 0x00]);

        // The footers and the first page headers of the test files
        foreach (var (name, file) in GetTestFiles())
        {
            var metadataLength = BitConverter.ToInt32(file, file.Length - 8);
            if (metadataLength > 0 && metadataLength < file.Length - 8)
            {
                yield return (name + "-footer", [3, 0, 0, 0, .. file.AsSpan(file.Length - 8 - metadataLength, metadataLength)]);
            }

            yield return (name + "-page", [4, 0, 0, 0, .. file.AsSpan(4, Math.Min(256, file.Length - 4))]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTestFiles()
    {
        foreach (var (name, data) in ParquetFileBuilder.GetSamples())
        {
            yield return ("built-" + name, data);
        }

        var assembly = typeof(GeoParquetFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(TestDataPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, resourceName);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (resourceName[TestDataPrefix.Length..].Replace('\\', '-').Replace('/', '-'), memory.ToArray());
        }
    }
}
