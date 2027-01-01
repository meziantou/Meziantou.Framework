using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Geo.Fuzz;

public static partial class GeoFuzzTargets
{
    /// <summary>
    /// <c>chunk, text</c>: the GeoJSON document, read by a stream whose reads return at most <c>1 + chunk % 64</c> bytes
    /// (or any number when <c>chunk</c> is 255). <see cref="GeoJson.ReadFeaturesAsync"/> returns the features that
    /// <see cref="GeoJson.Read"/> returns, and fails when it fails, with a <see cref="FormatException"/>. The members of the
    /// root object can be in any order; the streaming reader only differs when the root has several <c>type</c>,
    /// <c>features</c> or <c>name</c> members, or a <c>features</c> member and another type than <c>FeatureCollection</c>.
    /// The features of a collection are returned as soon as they are received: the stream is at most a read after the end of
    /// the feature.
    /// </summary>
    [FuzzTarget("geo-geojson-stream", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetGeoJsonStreamSeeds))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void GeoJsonStreamTarget(byte chunk, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var expected = Read(() => GeoJson.Read(new MemoryStream(bytes, writable: false)));
        using var stream = new ShortReadStream(bytes, GetChunkLength(chunk), canSeek: false);
        var positions = new List<long>();
        var (actual, error) = ReadAll(() => GeoJson.ReadFeaturesAsync(stream), () => positions.Add(stream.ReadPosition));
        if (IsAmbiguousGeoJson(bytes))
            return;

        FuzzAssert.Equal(expected is null, error is not null, $"GeoJson.Read and GeoJson.ReadFeaturesAsync disagree on whether the document is valid: {error?.Message}");
        if (expected is not null)
        {
            expected.Name = null;
            FuzzAssert.Equal(Describe(expected), Describe(actual), "GeoJson.ReadFeaturesAsync returns other features than GeoJson.Read");

            var ends = GetFeatureEnds(bytes);
            for (var i = 0; i < ends.Count; i++)
            {
                FuzzAssert.True(positions[i] < (long)ends[i] + GetChunkLength(chunk), $"The feature {i} ends at {ends[i]}, and was returned after reading {positions[i]} bytes");
            }
        }
    }

    private static int GetPreambleLength(byte[] data) => data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;

    /// <summary>Gets the position of the end of the items of the <c>features</c> array of a valid document, none when it has no such array.</summary>
    private static List<int> GetFeatureEnds(byte[] data)
    {
        var ends = new List<int>();
        var offset = GetPreambleLength(data);
        var reader = new Utf8JsonReader(data.AsSpan(offset));
        var isInFeatures = false;
        while (reader.Read())
        {
            if (reader.CurrentDepth is 1)
            {
                isInFeatures = reader.TokenType switch
                {
                    JsonTokenType.PropertyName => IsFeatures(ref reader),
                    JsonTokenType.StartArray => isInFeatures,
                    _ => false,
                };
            }
            else if (isInFeatures && reader.CurrentDepth is 2 && reader.TokenType is JsonTokenType.EndObject)
            {
                ends.Add(offset + (int)reader.BytesConsumed);
            }
        }

        return ends;

        static bool IsFeatures(ref Utf8JsonReader reader)
        {
            try
            {
                return reader.ValueTextEquals("features"u8);
            }
            catch (InvalidOperationException)
            {
                // An escaped unpaired surrogate
                return false;
            }
        }
    }

    /// <summary>
    /// <c>chunk</c>, then the input of the shapefile target: <see cref="Shapefile.ReadFeaturesAsync(Stream, Stream?, ShapefileReaderOptions?, CancellationToken)"/>
    /// and <see cref="Shapefile.ReadZipFeaturesAsync"/> return the features that <see cref="Shapefile.Read(Stream, Stream?, ShapefileReaderOptions?)"/>
    /// and <see cref="Shapefile.ReadZip(Stream, ShapefileReaderOptions?)"/> return, from streams whose reads return at most
    /// <c>1 + chunk % 64</c> bytes, and fail when they fail. The files of an archive are read with a limit of their length,
    /// and are not with a limit of a byte.
    /// </summary>
    [FuzzTarget("geo-shapefile-stream")]
    [FuzzSeedSource(nameof(GetShapefileStreamSeeds))]
    [FuzzDictionary(nameof(ShapefileTokens))]
    internal static void ShapefileStreamTarget(byte chunk, byte flags, byte lengthByte1, byte lengthByte2, ReadOnlySpan<byte> data)
    {
        var length = lengthByte1 | (lengthByte2 << 8);
        var shp = data[..Math.Min(length, data.Length)].ToArray();
        var dbf = (flags & 1) is 0 ? null : data[shp.Length..].ToArray();
        var options = new ShapefileReaderOptions { Encoding = (flags & 4) is 0 ? null : Encoding.Latin1 };
        var chunkLength = GetChunkLength(chunk);

        GeoFeatureCollection? expected;
        List<GeoFeature> actual;
        Exception? error;
        if ((flags & 2) is 0)
        {
            expected = Read(() => Shapefile.Read(new MemoryStream(shp, writable: false), dbf is null ? null : new MemoryStream(dbf, writable: false), options));
            (actual, error) = ReadAll(() => Shapefile.ReadFeaturesAsync(new ShortReadStream(shp, chunkLength, canSeek: false), dbf is null ? null : new ShortReadStream(dbf, chunkLength, canSeek: false), options));
        }
        else
        {
            var zip = Zip(shp, dbf);
            expected = Read(() => Shapefile.ReadZip(new MemoryStream(zip, writable: false), options));
            (actual, error) = ReadAll(() => Shapefile.ReadZipFeaturesAsync(new ShortReadStream(zip, chunkLength, canSeek: true), options: options));

            // Nothing is read beyond the length of the files
            options.MaxDocumentLength = shp.Length + (dbf?.Length ?? 0);
            var limited = Read(() => Shapefile.ReadZip(new MemoryStream(zip, writable: false), options));
            FuzzAssert.Equal(expected is null ? "null" : Describe(expected), limited is null ? "null" : Describe(limited), "Shapefile.ReadZip returns other features with a limit of the length of the files");

            // A file has a header of more than a byte
            options.MaxDocumentLength = 1;
            FuzzAssert.True(Read(() => Shapefile.ReadZip(new MemoryStream(zip, writable: false), options)) is null, "Shapefile.ReadZip reads more than the limit");
            FuzzAssert.True(ReadAll(() => Shapefile.ReadZipFeaturesAsync(new ShortReadStream(zip, chunkLength, canSeek: true), options: options)).Error is FormatException, "Shapefile.ReadZipFeaturesAsync reads more than the limit");
        }

        FuzzAssert.Equal(expected is null, error is not null, $"Shapefile.Read and Shapefile.ReadFeaturesAsync disagree on whether the files are valid: {error?.Message}");
        if (expected is not null)
        {
            expected.Name = null;
            FuzzAssert.Equal(Describe(expected), Describe(actual), "Shapefile.ReadFeaturesAsync returns other features than Shapefile.Read");
        }
    }

    /// <summary>
    /// <c>chunk</c>, then the input of the FlatGeobuf target. <see cref="FlatGeobuf.ReadFeaturesAsync(Stream, FlatGeobufReaderOptions?, CancellationToken)"/>
    /// returns the features of <see cref="FlatGeobuf.Read(ReadOnlySpan{byte}, FlatGeobufReaderOptions?)"/>, from a stream that
    /// cannot seek and whose reads return at most <c>1 + chunk % 64</c> bytes, and fails when it fails. With a box (bit 0 of
    /// <c>options</c>), a seekable stream reads the features of the spatial index, as the reader of memory does, and a
    /// stream that cannot seek reads the features whose bounds intersect the box. A read that only visits a part of the
    /// data may succeed where a read of the whole data fails.
    /// </summary>
    [FuzzTarget("geo-flatgeobuf-stream", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetFlatGeobufStreamSeeds))]
    [FuzzDictionary(nameof(FlatGeobufTokens))]
    internal static void FlatGeobufStreamTarget(byte chunk, byte options, ReadOnlySpan<byte> data)
    {
        var box = ReadSearchBox(ref data);
        var bytes = data.ToArray();
        var chunkLength = GetChunkLength(chunk);

        var expected = Read(() => FlatGeobuf.Read(bytes));
        var (actual, error) = ReadAll(() => FlatGeobuf.ReadFeaturesAsync(new ShortReadStream(bytes, chunkLength, canSeek: false)));
        FuzzAssert.Equal(expected is null, error is not null, $"FlatGeobuf.Read and FlatGeobuf.ReadFeaturesAsync disagree on whether the data is valid: {error?.Message}");
        if (expected is not null)
        {
            expected.Name = null;
            FuzzAssert.Equal(Describe(expected), Describe(actual), "FlatGeobuf.ReadFeaturesAsync returns other features than FlatGeobuf.Read");
        }

        if ((options & 1) is 0)
            return;

        var readerOptions = new FlatGeobufReaderOptions { Bounds = box };
        var bounded = Read(() => FlatGeobuf.Read(bytes, readerOptions));
        var (seekable, seekableError) = ReadAll(() => FlatGeobuf.ReadFeaturesAsync(new ShortReadStream(bytes, chunkLength, canSeek: true), readerOptions));
        if (bounded is not null)
        {
            bounded.Name = null;
            FuzzAssert.True(seekableError is null, $"FlatGeobuf.ReadFeaturesAsync fails on a seekable stream with a box, where FlatGeobuf.Read succeeds: {seekableError?.Message}");
            FuzzAssert.Equal(Describe(bounded), Describe(seekable), "FlatGeobuf.ReadFeaturesAsync with a box returns other features than FlatGeobuf.Read with the box");
        }

        var (scanned, scannedError) = ReadAll(() => FlatGeobuf.ReadFeaturesAsync(new ShortReadStream(bytes, chunkLength, canSeek: false), readerOptions));
        if (expected is not null)
        {
            FuzzAssert.True(scannedError is null, $"FlatGeobuf.ReadFeaturesAsync fails on a stream that cannot seek with a box, where FlatGeobuf.Read succeeds: {scannedError?.Message}");
            var filtered = new GeoFeatureCollection(expected.Where(feature => feature.Geometry?.GetBounds() is { } bounds && box.Intersects(bounds)));
            FuzzAssert.Equal(Describe(filtered), Describe(scanned), "FlatGeobuf.ReadFeaturesAsync with a box on a stream that cannot seek does not return the features that intersect the box");
        }
    }

    // The seeds of the targets that read the whole data, read 1, 7 and any number of bytes at a time
    private static IEnumerable<(string Name, byte[] Data)> GetGeoJsonStreamSeeds()
    {
        foreach (var seed in WithChunks(GetGeoJsonSeeds()))
        {
            yield return seed;
        }

        // The tokens and the features cut by the end of a read
        const string Escaped = """{"na\u006de":"a\"b\\" , "type":"FeatureCollection","other":{"features":[{}],"a":[1,{"b":-1.5e+10}]},"features":[{"type":"Feature","id":1,"properties":{"a\"" :"\\","b":12345.678}} , {"type":"Feature","id":"b"}],"bbox":[1,2,3,4]}""";
        byte[] chunks = [0, 1, 2, 6, 63];
        foreach (var chunk in chunks)
        {
            yield return ($"cut-tokens-{chunk + 1}", [chunk, .. Encoding.UTF8.GetBytes(Escaped)]);
        }

        yield return ("cut-bom", [0, .. Encoding.UTF8.Preamble, .. """{"type":"FeatureCollection","features":[{"type":"Feature","id":1},{"type":"Feature","id":2}]}"""u8]);
        yield return ("long-string", [0, .. Encoding.UTF8.GetBytes("""{"type":"FeatureCollection","features":[{"type":"Feature","properties":{"a":""" + "\"" + new string('a', 2000) + "\"" + new string(' ', 2000) + "}}]}")]);
        yield return ("long-number", [0, .. Encoding.UTF8.GetBytes("""{"type":"FeatureCollection","features":[{"type":"Feature","properties":{"a":0.""" + new string('1', 2000) + "}}]}")]);
        yield return ("truncated-string", [0, .. """{"type":"FeatureCollection","features":[{"type":"Feature","id":"a\"""u8]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetShapefileStreamSeeds() => WithChunks(GetShapefileSeeds());

    private static IEnumerable<(string Name, byte[] Data)> GetFlatGeobufStreamSeeds() => WithChunks(GetFlatGeobufSeeds());

    private static IEnumerable<(string Name, byte[] Data)> WithChunks(IEnumerable<(string Name, byte[] Data)> seeds)
    {
        byte[] chunks = [0, 6, 255];
        var i = 0;
        foreach (var seed in seeds)
        {
            var chunk = chunks[i++ % chunks.Length];
            yield return (seed.Name, [chunk, .. seed.Data.ToArray()]);
        }
    }

    private static int GetChunkLength(byte chunk) => chunk is 255 ? int.MaxValue : 1 + (chunk % 64);

    /// <summary>Enumerates the features of a streaming reader: the features read, and the <see cref="FormatException"/> that stopped it.</summary>
    private static (List<GeoFeature> Features, FormatException? Error) ReadAll(Func<IAsyncEnumerable<GeoFeature>> read, Action? onFeature = null)
    {
        var features = new List<GeoFeature>();
        try
        {
            var enumerator = read().GetAsyncEnumerator();
            try
            {
                while (WaitMoveNext(enumerator.MoveNextAsync()))
                {
                    features.Add(enumerator.Current);
                    onFeature?.Invoke();
                }
            }
            finally
            {
                WaitDispose(enumerator.DisposeAsync());
            }

            return (features, null);
        }
        catch (FormatException ex)
        {
            return (features, ex);
        }

        // The streams complete synchronously
        static bool WaitMoveNext(ValueTask<bool> task)
        {
            FuzzAssert.True(task.IsCompleted, "A streaming reader did not complete synchronously on a stream that completes synchronously");
            return task.GetAwaiter().GetResult();
        }

        static void WaitDispose(ValueTask task)
        {
            FuzzAssert.True(task.IsCompleted, "A streaming reader did not complete synchronously on a stream that completes synchronously");
            task.GetAwaiter().GetResult();
        }
    }

    private static string Describe(List<GeoFeature> features) => Describe(new GeoFeatureCollection(features));

    // The documented differences of the streaming reader: it streams the first "features" array of the root object, and
    // checks its type once the features are returned
    private static bool IsAmbiguousGeoJson(byte[] data)
    {
        try
        {
            using var document = JsonDocument.Parse(data.AsMemory(GetPreambleLength(data)));
            if (document.RootElement.ValueKind is not JsonValueKind.Object)
                return false;

            var types = 0;
            var features = 0;
            var names = 0;
            var isFeatureCollection = false;
            var isInvalidType = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (NameEquals(property, "type"))
                {
                    types++;
                    isInvalidType = false;
                    try
                    {
                        isFeatureCollection = property.Value.ValueKind is JsonValueKind.String && property.Value.ValueEquals("FeatureCollection");
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                    {
                        // An escaped unpaired surrogate in the type: both readers reject it when it is the only type, and the
                        // other members are still counted
                        isFeatureCollection = false;
                        isInvalidType = true;
                    }
                }
                else if (NameEquals(property, "features"))
                {
                    features++;
                }
                else if (NameEquals(property, "name"))
                {
                    names++;
                }
            }

            return types > 1 || features > 1 || names > 1 || (features is 1 && !isFeatureCollection && !isInvalidType);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            // Invalid JSON
            return false;
        }

        // A member name with an escaped unpaired surrogate cannot be unescaped (InvalidOperationException): it is none of the
        // names, and the other members are still counted
        static bool NameEquals(JsonProperty property, string name)
        {
            try
            {
                return property.NameEquals(name);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return false;
            }
        }
    }
}
