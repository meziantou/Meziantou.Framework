using System.Text;

namespace Meziantou.Framework.Geo.Tests;

public sealed class GeoJsonSequenceTests
{
    private const string Point1 = """{"type":"Feature","id":"a","geometry":{"type":"Point","coordinates":[1,2]},"properties":{"name":"A\nB"}}""";
    private const string Point2 = """{"type":"Feature","geometry":null,"properties":{}}""";

    private static async Task<List<GeoFeature>> ReadAllAsync(Stream stream)
    {
        var features = new List<GeoFeature>();
        await foreach (var feature in GeoJsonSequence.ReadFeaturesAsync(stream))
        {
            features.Add(feature);
        }

        return features;
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData(" \r\n\n ", 0)]
    [InlineData("\u001E", 0)]
    [InlineData("\u001E\u001E\n\u001E", 0)]
    [InlineData(Point1, 1)]
    [InlineData(Point1 + "\n" + Point2, 2)]
    [InlineData("\uFEFF" + Point1 + "\r\n\r\n" + Point2 + "\r\n", 2)]
    [InlineData("\u001E" + Point1 + "\n\u001E" + Point2 + "\n", 2)]
    [InlineData("\uFEFF \n\u001E" + Point1 + "\u001E\u001E" + Point2, 2)]
    [InlineData("\u001E{\n\"type\": \"Point\",\r\n\"coordinates\": [1, 2]\n}\n", 1)]
    [InlineData("""{"type":"FeatureCollection","features":[""" + Point1 + "," + Point2 + "]}\n" + Point1, 3)]
    [InlineData("""{"type":"FeatureCollection","features":[]}""" + "\n" + """{"type":"Point","coordinates":[1,2]}""", 1)]
    public async Task Read(string text, int count)
    {
        var expected = GeoJsonSequence.Parse(text);
        Assert.HasCount(count, expected);
        var data = Encoding.UTF8.GetBytes(text);
        Assert.Equal(GeoJson.Format(expected), GeoJson.Format(GeoJsonSequence.Read(new MemoryStream(data))));
        foreach (var length in new[] { 1, 2, 7, int.MaxValue })
        {
            using var stream = new CountingStream(data, canSeek: false, maxReadLength: length);
            Assert.Equal(GeoJson.Format(expected), GeoJson.Format(new GeoFeatureCollection(await ReadAllAsync(stream))));
        }
    }

    [Theory]
    [InlineData("{", 0)]
    [InlineData(Point1 + "\n{\"type\":", 1)]
    [InlineData(Point1 + "\n[]", 1)]
    [InlineData(Point1 + Point2, 0)]
    [InlineData(Point1 + "\n\u001E" + Point2, 1)]
    [InlineData("\u001E" + Point1 + "\n\u001E{\"type\":\u001E" + Point2, 1)]
    [InlineData("\u001E" + Point1 + "\n" + Point2, 0)]
    [InlineData(Point2 + "\n" + """{"type":"Feature","properties":{"a":"\ud800"}}""", 1)]
    public async Task Read_Invalid(string text, int count)
    {
        var data = Encoding.UTF8.GetBytes(text);
        Assert.Throws<FormatException>(() => GeoJsonSequence.Parse(text));
        Assert.Throws<FormatException>(() => GeoJsonSequence.Read(new MemoryStream(data)));

        // The features of the records before the invalid one are returned
        var enumerator = GeoJsonSequence.ReadFeaturesAsync(new MemoryStream(data)).GetAsyncEnumerator();
        for (var i = 0; i < count; i++)
        {
            Assert.True(await enumerator.MoveNextAsync());
        }

        await Assert.ThrowsAsync<FormatException>(async () => await enumerator.MoveNextAsync());
    }

    [Fact]
    public void Parse_UnpairedSurrogate() => Assert.Throws<FormatException>(() => GeoJsonSequence.Parse("\"\ud800\""));

    [Fact]
    public async Task ReadFeaturesAsync_Streams()
    {
        // The first feature is returned before the rest of the data is read, and a record can be larger than the buffer
        var large = """{"type":"Feature","geometry":null,"properties":{"a":""" + "\"" + new string('x', 300_000) + "\"}}";
        var data = Encoding.UTF8.GetBytes(string.Join('\n', Enumerable.Repeat(Point1, 5000)) + "\n" + large + "\n" + Point2);
        using var stream = new CountingStream(data, canSeek: false);
        var features = new List<GeoFeature>();
        await foreach (var feature in GeoJsonSequence.ReadFeaturesAsync(stream))
        {
            if (features.Count is 0)
            {
                Assert.True(stream.BytesRead < data.Length / 2);
            }

            features.Add(feature);
        }

        Assert.HasCount(5002, features);
        Assert.HasCount(300_000, Assert.IsType<string>(features[5000].Properties["a"]));
    }

    [Fact]
    public async Task ReadFeaturesAsync_Cancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in GeoJsonSequence.ReadFeaturesAsync(new MemoryStream([1]), cancellation.Token))
            {
            }
        });
    }

    [Fact]
    public async Task Write()
    {
        GeoFeatureCollection features = [.. GeoJson.Parse(Point1), .. GeoJson.Parse(Point2)];
        features.Name = "ignored";
        Assert.Equal("\u001E" + Point1 + "\n\u001E" + Point2 + "\n", GeoJsonSequence.Format(features));
        Assert.Equal(Point1 + "\n" + Point2 + "\n", GeoJsonSequence.Format(features, new GeoJsonSequenceWriterOptions { NewlineDelimited = true }));
        Assert.Equal(
            """{"type":"Feature","id":"a","bbox":[1,2,1,2],"geometry":{"type":"Point","bbox":[1,2,1,2],"coordinates":[1,2]},"properties":{"name":"A\nB"}}""" + "\n" + Point2 + "\n",
            GeoJsonSequence.Format(features, new GeoJsonSequenceWriterOptions { NewlineDelimited = true, WriteBoundingBoxes = true }));
        Assert.Equal("", GeoJsonSequence.Format([]));

        using var stream = new MemoryStream();
        await GeoJsonSequence.WriteAsync(features.ToAsyncEnumerable(), stream);
        Assert.Equal(GeoJsonSequence.Format(features), Encoding.UTF8.GetString(stream.ToArray()));
        Assert.True(stream.CanWrite);
    }

    [Fact]
    public void Write_IndentedElement()
    {
        // The objects of the properties are written on the line of the feature
        var features = GeoJson.Parse("""
            {"type":"Feature","geometry":null,"properties":{"a":{
              "b": [1,
              2] } } }
            """);
        Assert.Equal("""{"type":"Feature","geometry":null,"properties":{"a":{"b":[1,2]}}}""" + "\n", GeoJsonSequence.Format(features, new GeoJsonSequenceWriterOptions { NewlineDelimited = true }));
    }

    [Fact]
    public async Task Write_NotFinite()
    {
        GeoFeatureCollection features = [.. GeoJson.Parse(Point1), new GeoFeature(new GeoPoint(new(double.NaN, 1)))];
        using var stream = new MemoryStream();
        Assert.Throws<ArgumentException>("features", () => GeoJsonSequence.Write(features, stream));
        Assert.Equal(0, stream.Length);
        await Assert.ThrowsAsync<ArgumentException>("features", () => GeoJsonSequence.WriteAsync(features.ToAsyncEnumerable(), stream));
        Assert.Equal("\u001E" + Point1 + "\n", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public async Task Convert_Example()
    {
        File.WriteAllText("large.geojson", """{"type":"FeatureCollection","features":[""" + Point1 + "," + Point2 + "]}");

        #region Geo_GeoJsonSequenceConvert
        // Only the feature being converted is in memory
        await using (var input = File.OpenRead("large.geojson"))
        await using (var output = File.Create("large.geojsonl"))
        {
            await GeoJsonSequence.WriteAsync(GeoJson.ReadFeaturesAsync(input), output, new GeoJsonSequenceWriterOptions { NewlineDelimited = true });
        }

        await using (var stream = File.OpenRead("large.geojsonl"))
        {
            await foreach (var feature in GeoJsonSequence.ReadFeaturesAsync(stream))
            {
                Assert.NotNull(feature.Properties);
            }
        }
        #endregion

        Assert.Equal(Point1 + "\n" + Point2 + "\n", File.ReadAllText("large.geojsonl"));
    }
}
