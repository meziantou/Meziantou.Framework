using System.Xml;
using Meziantou.Framework.Geo.Internals;
using static Meziantou.Framework.Geo.Internals.XmlElementReader;

namespace Meziantou.Framework.Geo;

/// <summary>Reads TCX, the Training Center XML format: the activities and the courses of Garmin devices and of sports applications.</summary>
/// <remarks>
/// <para>
/// The reader returns one feature per <c>Activity</c> and <c>Course</c>, those of the multi-sport sessions included: a
/// <see cref="GeoMultiLineString"/> with one line per <c>Track</c>. A <c>CoursePoint</c> is a <see cref="GeoPoint"/>, after
/// the course that contains it. The <c>AltitudeMeters</c> and the <c>Time</c> of a point are its
/// <see cref="GeoPosition.Altitude"/> and its <see cref="GeoPosition.Time"/> (UTC when the text has no offset). The heart
/// rate, the cadence, the distance and, from the Garmin activity extension, the speed, the power and the running cadence
/// are the columns of <see cref="GeoFeature.PositionData"/>, named by the constants of <see cref="GeoPositionData"/>.
/// The ones that are not finite numbers are ignored.
/// </para>
/// <para>
/// The <c>Id</c> of an activity is the <see cref="GeoFeature.Id"/>. The properties are the ones of <see cref="Gpx"/>, so
/// <see cref="Gpx.Write"/> can write the features: <see cref="Gpx.TypePropertyName"/> (<c>trk</c> or <c>wpt</c>), the
/// <c>name</c> of a course or of a course point, the <c>type</c> (the <c>Sport</c> of an activity, the <c>PointType</c> of
/// a course point), the <c>desc</c> (the <c>Notes</c>), and the <c>time</c> of a course point as a
/// <see cref="DateTimeOffset"/>.
/// </para>
/// <para>
/// The points without a position are skipped, as are the tracks, the activities and the courses without any position, such
/// as the activities of an indoor trainer. The summaries of the laps, the workouts, the devices and the other extensions
/// are ignored.
/// </para>
/// </remarks>
public static class Tcx
{
    private const string ActivityExtensionNamespace = "http://www.garmin.com/xmlschemas/ActivityExtension/v2";

    /// <summary>Reads the activities and the courses of a TCX document.</summary>
    /// <param name="tcx">The TCX text.</param>
    /// <returns>One feature per activity, course and course point, in the order of the document.</returns>
    /// <exception cref="FormatException">The text is not valid XML or not TCX.</exception>
    public static GeoFeatureCollection Parse(string tcx)
    {
        ArgumentNullException.ThrowIfNull(tcx);
        using var textReader = new StringReader(tcx);
        using var reader = XmlReader.Create(textReader, CreateSettings());
        return ReadDocument(reader);
    }

    /// <summary>Reads the activities and the courses of a TCX document.</summary>
    /// <param name="stream">The TCX document. Its encoding is read from the XML declaration, UTF-8 by default. It is left open.</param>
    /// <returns>One feature per activity, course and course point, in the order of the document.</returns>
    /// <exception cref="FormatException">The document is not valid XML or not TCX.</exception>
    public static GeoFeatureCollection Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using (var reader = XmlStreamReader.Open(stream, CreateSettings(), "The document is not valid XML: "))
        {
            return ReadDocument(reader);
        }
    }

    private static GeoFeatureCollection ReadDocument(XmlReader reader)
    {
        try
        {
            if (reader.MoveToContent() is not XmlNodeType.Element || reader.LocalName is not "TrainingCenterDatabase")
                throw new FormatException("The root element of a TCX document must be 'TrainingCenterDatabase'.");

            var ns = reader.NamespaceURI;
            var collection = new GeoFeatureCollection();
            for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
            {
                switch (GetName(reader, ns))
                {
                    case "Activities":
                        ReadActivities(reader, ns, collection);
                        break;

                    case "Courses":
                        for (var child = MoveToFirstChild(reader); child; child = MoveToNextChild(reader))
                        {
                            if (GetName(reader, ns) is "Course")
                            {
                                ReadActivity(reader, ns, collection);
                            }
                            else
                            {
                                reader.Skip();
                            }
                        }

                        break;

                    default:
                        reader.Skip();
                        break;
                }
            }

            return collection;
        }
        catch (XmlException ex)
        {
            throw new FormatException("The document is not valid XML: " + ex.Message, ex);
        }
    }

    private static string? GetName(XmlReader reader, string ns) => reader.NamespaceURI == ns ? reader.LocalName : null;

    private static void ReadActivities(XmlReader reader, string ns, GeoFeatureCollection collection)
    {
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            switch (GetName(reader, ns))
            {
                case "Activity":
                    ReadActivity(reader, ns, collection);
                    break;

                // A multi-sport session has a FirstSport, then NextSport elements, with an activity each
                case "MultiSportSession":
                    for (var sport = MoveToFirstChild(reader); sport; sport = MoveToNextChild(reader))
                    {
                        if (GetName(reader, ns) is not ("FirstSport" or "NextSport"))
                        {
                            reader.Skip();
                            continue;
                        }

                        for (var child = MoveToFirstChild(reader); child; child = MoveToNextChild(reader))
                        {
                            if (GetName(reader, ns) is "Activity")
                            {
                                ReadActivity(reader, ns, collection);
                            }
                            else
                            {
                                reader.Skip();
                            }
                        }
                    }

                    break;

                default:
                    reader.Skip();
                    break;
            }
        }
    }

    // Reads an Activity, whose tracks are in its laps, or a Course, whose tracks are its children
    private static void ReadActivity(XmlReader reader, string ns, GeoFeatureCollection collection)
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal) { [Gpx.TypePropertyName] = "trk" };
        if (reader.GetAttribute("Sport") is { } sport)
        {
            properties["type"] = sport;
        }

        string? id = null;
        var data = new GeoPositionDataBuilder();
        var lines = new List<GeoLineString>();
        var points = new List<GeoFeature>();
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            switch (GetName(reader, ns))
            {
                case "Id":
                    id = ReadOptionalText(reader);
                    break;

                case "Name":
                    SetText(properties, "name", ReadOptionalText(reader));
                    break;

                case "Notes":
                    SetText(properties, "desc", ReadOptionalText(reader));
                    break;

                case "Lap":
                    for (var child = MoveToFirstChild(reader); child; child = MoveToNextChild(reader))
                    {
                        if (GetName(reader, ns) is "Track")
                        {
                            ReadTrack(reader, ns, lines, data);
                        }
                        else
                        {
                            reader.Skip();
                        }
                    }

                    break;

                case "Track":
                    ReadTrack(reader, ns, lines, data);
                    break;

                case "CoursePoint":
                    if (ReadCoursePoint(reader, ns) is { } point)
                    {
                        points.Add(point);
                    }

                    break;

                default:
                    reader.Skip();
                    break;
            }
        }

        if (lines.Count > 0)
        {
            collection.Add(new GeoFeature(new GeoMultiLineString(lines), properties, id) { PositionData = data.Build() });
        }

        foreach (var point in points)
        {
            collection.Add(point);
        }
    }

    private static void SetText(Dictionary<string, object?> properties, string name, string? value)
    {
        if (value is not null)
        {
            properties[name] = value;
        }
    }

    private static GeoFeature? ReadCoursePoint(XmlReader reader, string ns)
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal) { [Gpx.TypePropertyName] = "wpt" };
        GeoPosition? position = null;
        double? altitude = null;
        DateTimeOffset? time = null;
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            switch (GetName(reader, ns))
            {
                case "Name":
                    SetText(properties, "name", ReadOptionalText(reader));
                    break;
                case "PointType":
                    SetText(properties, "type", ReadOptionalText(reader));
                    break;
                case "Notes":
                    SetText(properties, "desc", ReadOptionalText(reader));
                    break;
                case "Position":
                    position = ReadPosition(reader, ns);
                    break;
                case "AltitudeMeters":
                    altitude = ReadAltitude(reader);
                    break;
                case "Time":
                    time = ReadTime(reader);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        if (time is not null)
        {
            properties["time"] = time;
        }

        return position is { } value ? new GeoFeature(new GeoPoint(value with { Altitude = altitude, Time = time }), properties) : null;
    }

    private static void ReadTrack(XmlReader reader, string ns, List<GeoLineString> lines, GeoPositionDataBuilder data)
    {
        var positions = new List<GeoPosition>();
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            if (GetName(reader, ns) is not "Trackpoint")
            {
                reader.Skip();
            }
            else if (ReadTrackPoint(reader, ns, data) is { } position)
            {
                positions.Add(position);
            }
        }

        if (positions.Count > 0)
        {
            lines.Add(new GeoLineString(positions));
        }
    }

    private static GeoPosition? ReadTrackPoint(XmlReader reader, string ns, GeoPositionDataBuilder data)
    {
        GeoPosition? position = null;
        double? altitude = null, distance = null, heartRate = null, cadence = null, runCadence = null, speed = null, power = null;
        DateTimeOffset? time = null;
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            switch (GetName(reader, ns))
            {
                case "Time":
                    time = ReadTime(reader);
                    break;
                case "Position":
                    position = ReadPosition(reader, ns);
                    break;
                case "AltitudeMeters":
                    altitude = ReadAltitude(reader);
                    break;
                case "DistanceMeters":
                    distance = ReadOptionalNumber(reader);
                    break;
                case "Cadence":
                    cadence = ReadOptionalNumber(reader);
                    break;
                case "HeartRateBpm":
                    for (var child = MoveToFirstChild(reader); child; child = MoveToNextChild(reader))
                    {
                        if (GetName(reader, ns) is "Value")
                        {
                            heartRate = ReadOptionalNumber(reader);
                        }
                        else
                        {
                            reader.Skip();
                        }
                    }

                    break;
                case "Extensions":
                    for (var child = MoveToFirstChild(reader); child; child = MoveToNextChild(reader))
                    {
                        if (GetName(reader, ActivityExtensionNamespace) is not "TPX")
                        {
                            reader.Skip();
                            continue;
                        }

                        for (var value = MoveToFirstChild(reader); value; value = MoveToNextChild(reader))
                        {
                            switch (GetName(reader, ActivityExtensionNamespace))
                            {
                                case "Speed":
                                    speed = ReadOptionalNumber(reader);
                                    break;
                                case "RunCadence":
                                    runCadence = ReadOptionalNumber(reader);
                                    break;
                                case "Watts":
                                    power = ReadOptionalNumber(reader);
                                    break;
                                default:
                                    reader.Skip();
                                    break;
                            }
                        }
                    }

                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        if (position is not { } result)
            return null;

        data.Set(GeoPositionData.HeartRate, heartRate);
        data.Set(GeoPositionData.Cadence, cadence ?? runCadence);
        data.Set(GeoPositionData.Distance, distance);
        data.Set(GeoPositionData.Speed, speed);
        data.Set(GeoPositionData.Power, power);
        data.MoveNext();
        return result with { Altitude = altitude, Time = time };
    }

    private static GeoPosition ReadPosition(XmlReader reader, string ns)
    {
        string? latitude = null;
        string? longitude = null;
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            switch (GetName(reader, ns))
            {
                case "LatitudeDegrees":
                    latitude = ReadOptionalText(reader);
                    break;
                case "LongitudeDegrees":
                    longitude = ReadOptionalText(reader);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return new GeoPosition(ParseDegrees(longitude, "LongitudeDegrees", 180), ParseDegrees(latitude, "LatitudeDegrees", 90));
    }

    private static double ParseDegrees(string? text, string element, double limit)
    {
        var value = ParseNumber(text ?? "", element);
        if (!(Math.Abs(value) <= limit))
            throw new FormatException($"The '{element}' element must be a number from -{limit} to {limit}: '{text}'.");

        return value;
    }

    private static double? ReadAltitude(XmlReader reader)
    {
        var text = reader.ReadElementContentAsString();
        return string.IsNullOrWhiteSpace(text) ? null : ParseNumber(text, "AltitudeMeters");
    }

    private static DateTimeOffset? ReadTime(XmlReader reader)
    {
        var text = reader.ReadElementContentAsString();
        return string.IsNullOrWhiteSpace(text) ? null : ParseTime(text, "Time");
    }
}
