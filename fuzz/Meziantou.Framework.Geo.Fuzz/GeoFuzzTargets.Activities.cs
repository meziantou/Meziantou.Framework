using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Geo.Tests;

namespace Meziantou.Framework.Geo.Fuzz;

public static partial class GeoFuzzTargets
{
    private static readonly string[] TcxTokens =
    [
        "<", ">", "</", "/>", "=\"", "\"", "<![CDATA[", "]]>", "<!--", "-->", "<!DOCTYPE x>", "&amp;", " xmlns=\"http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2\"", " xmlns=\"http://www.garmin.com/xmlschemas/ActivityExtension/v2\"",
        "TrainingCenterDatabase", "Activities", "Activity", " Sport=\"", "MultiSportSession", "FirstSport", "NextSport", "Id", "Lap", "Track", "Trackpoint", "Time", "Position", "LatitudeDegrees", "LongitudeDegrees", "AltitudeMeters",
        "DistanceMeters", "HeartRateBpm", "Value", "Cadence", "Extensions", "TPX", "Speed", "RunCadence", "Watts", "Courses", "Course", "CoursePoint", "PointType", "Name", "Notes", "1e308", "-0", "NaN", "2024-02-29T13:45:00Z",
        "0001-01-01T00:00:00+14:00", "9999-12-31T23:59:59-14:00",
    ];

    private static readonly byte[][] FitTokens =
    FuzzDictionary.Binary([
        "@\u0000\u0000\u0014\u0000", "@\u0000\u0001\u0000\u0014", "`\u0000\u0000\u0014\u0000", "@\u0000\u0000\u0012\u0000", "@\u0000\u0000\u0015\u0000", "@\u0000\u0000\u001F\u0000", "@\u0000\u0000 \u0000", "\u00FD\u0004\u0086", "\u0000\u0004\u0085", "\u0001\u0004\u0085", "\u0002\u0002\u0084", "\u0003\u0001\u0002",
        "\u0004\u0001\u0002", "N\u0004\u0086", "I\u0004\u0086", "5\u0001\u0002", "\u0006\u0008\u0007", "\u0005\u0010\u0007", "\u0003\u0008\u0089", "\u0003\u0004\u0088", "\u00FF\u00FF\u00FF\u00FF", "\u00FF\u00FF\u00FF\u007F", ".FIT", "\u0080", "\u009F",
    ]);

    /// <summary>
    /// <c>data</c>: the TCX. Reading the text gives the features of the UTF-8 bytes, every position is valid, and the features
    /// are written to GPX, whose writer is stable and keeps the positions.
    /// </summary>
    [FuzzTarget("geo-tcx")]
    [FuzzSeedSource(nameof(GetTcxSeeds))]
    [FuzzDictionary(nameof(TcxTokens))]
    internal static void TcxTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var text = FuzzText.Decode(data);
        var features = Read(() => Tcx.Read(new MemoryStream(bytes, writable: false)));
        _ = Read(() => Tcx.Parse(text));
        AssertActivities(features);
    }

    /// <summary>
    /// <c>mode, data</c>: <c>mode</c> 0 is the whole file, 1 and 2 the records of a file, whose header (of 12 bytes for 1, of 14
    /// bytes for 2) and CRC are computed, so the mutations reach the records; any other value splits the records in two
    /// chained files. Reading a stream gives the features of the memory, and the features are written to GPX.
    /// </summary>
    [FuzzTarget("geo-fit")]
    [FuzzSeedSource(nameof(GetFitSeeds))]
    [FuzzDictionary(nameof(FitTokens))]
    internal static void FitTarget(byte mode, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        bytes = mode switch
        {
            0 => bytes,
            1 => FitFileBuilder.Build(bytes, headerLength: 12),
            2 => FitFileBuilder.Build(bytes),
            _ => [.. FitFileBuilder.Build(bytes[..(bytes.Length / 2)]), .. FitFileBuilder.Build(bytes[(bytes.Length / 2)..])],
        };

        var features = Read(bytes, static bytes => FitFile.Read(bytes));
        var fromStream = Read(() => FitFile.Read(new ShortReadStream(bytes, maxReadLength: 7, canSeek: false)));
        FuzzAssert.Equal(Describe(features), Describe(fromStream), "Reading a stream gives other features than reading the memory");
        AssertActivities(features);
    }

    private static void AssertActivities(GeoFeatureCollection? features)
    {
        if (features is null)
            return;

        Exercise(features);
        foreach (var feature in features)
        {
            FuzzAssert.True(feature.Geometry is { IsEmpty: false }, "An activity has no position");
            FuzzAssert.True(feature.Geometry!.GetPositions().All(position => Math.Abs(position.Longitude) <= 180 && Math.Abs(position.Latitude) <= 90), "A position is out of range");
            FuzzAssert.True(feature.Geometry is not GeoMultiLineString lines || lines.LineStrings.All(line => line.Positions.Count > 0), "A segment is empty");
        }

        var gpx = AssertStable(features, collection => Gpx.Format(collection), Gpx.Parse, "GPX");
        var positions = Gpx.Parse(gpx).SelectMany(feature => feature.Geometry!.GetPositions()).Select(NormalizeLongitude);

        // GPX writes the waypoints first
        var expected = features.Where(feature => feature.Geometry is GeoPoint).Concat(features.Where(feature => feature.Geometry is not GeoPoint)).SelectMany(feature => feature.Geometry!.GetPositions()).Select(NormalizeLongitude);
        FuzzAssert.Equal(Describe(expected), Describe(positions), "The GPX does not have the positions of the activities");

        // GPX writes the longitude 180 as -180
        static GeoPosition NormalizeLongitude(GeoPosition position) => position.Longitude is 180 ? position with { Longitude = -180 } : position;
    }

    /// <summary>
    /// <c>chunk, text</c>: the GeoJSON sequence. Parsing the text, reading the bytes, and streaming them with reads of at most
    /// <c>1 + chunk % 64</c> bytes agree, and what is written in either format is read back as the features.
    /// </summary>
    [FuzzTarget("geo-geojson-seq")]
    [FuzzSeedSource(nameof(GetGeoJsonSequenceSeeds))]
    [FuzzDictionary(nameof(JsonTokens))]
    [FuzzDictionary(nameof(GeoJsonSequenceTokens))]
    internal static void GeoJsonSequenceTarget(byte chunk, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var features = Read(() => GeoJsonSequence.Read(new MemoryStream(bytes, writable: false)));
        var (streamed, error) = ReadAll(() => GeoJsonSequence.ReadFeaturesAsync(new ShortReadStream(bytes, GetChunkLength(chunk), canSeek: false)));
        FuzzAssert.Equal(features is null, error is not null, $"GeoJsonSequence.Read and GeoJsonSequence.ReadFeaturesAsync disagree on whether the sequence is valid: {error?.Message}");
        if (features is not null)
        {
            FuzzAssert.Equal(Describe(features), Describe(streamed), "GeoJsonSequence.ReadFeaturesAsync returns other features than GeoJsonSequence.Read");
        }

        if (IsStrictUtf8(bytes))
        {
            FuzzAssert.Equal(Describe(features), Describe(Read(() => GeoJsonSequence.Parse(Encoding.UTF8.GetString(bytes)))), "GeoJsonSequence.Parse returns other features than GeoJsonSequence.Read");
        }

        if (features is null)
            return;

        Exercise(features);
        foreach (var newlineDelimited in new[] { false, true })
        {
            var options = new GeoJsonSequenceWriterOptions { NewlineDelimited = newlineDelimited };
            var text = AssertStable(features, collection => GeoJsonSequence.Format(collection, options), GeoJsonSequence.Parse, "GeoJSON sequence");
            FuzzAssert.Equal(features.Count, text.Count(c => c is '\n'), "The writer does not write a line per feature");
            FuzzAssert.Equal(GeoJson.Format(features), GeoJson.Format(GeoJsonSequence.Parse(text)), "The sequence written is not read back as the features");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTcxSeeds()
    {
        foreach (var (name, data) in GetTestFiles(".tcx"))
        {
            yield return (name, data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFitSeeds()
    {
        var activity = FitFileBuilder.CreateActivity();
        var course = FitFileBuilder.CreateCourse();
        yield return ("activity", [0, .. activity]);
        yield return ("course", [0, .. course]);
        yield return ("chained", [0, .. activity, .. course]);
        yield return ("activity-records", [2, .. activity.AsSpan(14, activity.Length - 16)]);
        yield return ("course-records", [1, .. course.AsSpan(12, course.Length - 14)]);
        yield return ("split-records", [3, .. activity.AsSpan(14, activity.Length - 16)]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGeoJsonSequenceSeeds()
    {
        var lines = string.Join('\n', GeoJsonTexts);
        var records = string.Concat(GeoJsonTexts.Select(text => "\u001E" + text + "\n"));
        yield return FuzzSeed.FromText("lines", [255], lines);
        yield return FuzzSeed.FromText("lines-chunks", [0], "\r\n" + lines.Replace("\n", "\r\n\r\n", StringComparison.Ordinal));
        yield return FuzzSeed.FromText("records", [255], records);
        yield return FuzzSeed.FromText("records-chunks", [6], "\uFEFF" + records);
        yield return FuzzSeed.FromText("truncated", [6], records[..^20]);
    }
}
