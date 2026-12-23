using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using Meziantou.Framework.Geo.Internals;
using static Meziantou.Framework.Geo.Internals.XmlElementReader;

namespace Meziantou.Framework.Geo;

/// <summary>Reads and writes GPX, the GPS Exchange Format: the waypoints, routes and tracks of a GPS device or of a sports application.</summary>
/// <remarks>
/// <para>
/// The reader reads GPX 1.1 and GPX 1.0, and returns one feature per <c>wpt</c>, <c>rte</c> and <c>trk</c> element, in
/// the order of the document. A waypoint is a <see cref="GeoPoint"/>, a route is a <see cref="GeoLineString"/> of its
/// <c>rtept</c>, and a track is a <see cref="GeoMultiLineString"/> with one line per <c>trkseg</c>, even when it has a
/// single segment, so the type of the geometry tells a track from a route. The <c>ele</c> of a point becomes its
/// <see cref="GeoPosition.Altitude"/>, and its <c>time</c> its <see cref="GeoPosition.Time"/> (UTC when the text has no
/// offset). The <c>name</c> of the <c>metadata</c> (or of the <c>gpx</c> element in GPX 1.0)
/// becomes <see cref="GeoFeatureCollection.Name"/>.
/// </para>
/// <para>
/// The properties of a feature are the <see cref="TypePropertyName"/> property, <c>wpt</c>, <c>rte</c> or <c>trk</c>,
/// and the elements <c>name</c>, <c>cmt</c>, <c>desc</c>, <c>src</c> and <c>type</c> as a <see cref="string"/>, the
/// <c>sym</c> of a waypoint as a <see cref="string"/>, the <c>number</c> of a route or a track as a <see cref="double"/>,
/// the <c>time</c> of a waypoint as a <see cref="DateTimeOffset"/>, also kept as the time of its position, and the first
/// <c>link</c> as the <c>link</c>, <c>linkText</c> and <c>linkType</c> properties (<c>url</c> and <c>urlname</c> in
/// GPX 1.0). A waypoint also has its <c>magvar</c>, <c>geoidheight</c>, <c>sat</c>, <c>hdop</c>, <c>vdop</c>,
/// <c>pdop</c>, <c>ageofdgpsdata</c> and <c>dgpsid</c> as a <see cref="double"/>, and its <c>fix</c> as a
/// <see cref="string"/>. The features have no <see cref="GeoFeature.Id"/>.
/// </para>
/// <para>
/// The same elements of the points of the routes and tracks are the columns of <see cref="GeoFeature.PositionData"/>. So
/// are the sensors of the points and of the waypoints: the Garmin <c>TrackPointExtension</c> (versions 1 and 2), the
/// <c>power</c> element and the Garmin <c>PowerInWatts</c> element, and the <c>speed</c> and the <c>course</c> of
/// GPX 1.0, in the columns named by the constants of <see cref="GeoPositionData"/>. The metadata are the
/// <see cref="GeoFeatureCollection.Properties"/> <c>desc</c>, <c>author</c>, <c>authorEmail</c>, <c>authorLink</c>,
/// <c>copyright</c>, <c>copyrightYear</c>, <c>copyrightLicense</c>, <c>link</c>, <c>linkText</c>, <c>linkType</c>,
/// <c>keywords</c> (strings) and <c>time</c> (a <see cref="DateTimeOffset"/>). The links, the metadata, the sensors, the
/// quality data and the texts of the points are ignored when they are not valid. The other extensions and the other links
/// are ignored.
/// </para>
/// <para>
/// The writer writes GPX 1.1. A <see cref="GeoPoint"/> is a <c>wpt</c>, a <see cref="GeoMultiPoint"/> is one <c>wpt</c>
/// per point, a <see cref="GeoLineString"/> is a <c>rte</c>, and a <see cref="GeoMultiLineString"/> is a <c>trk</c> with
/// one <c>trkseg</c> per line, as the reader returns them and as GDAL writes them. When the <see cref="TypePropertyName"/>
/// property is <c>trk</c>, a <see cref="GeoLineString"/> is a track of one segment; when it is <c>rte</c>, a
/// <see cref="GeoMultiLineString"/> is one route per line. As GPX requires, the waypoints come first, then the routes, then
/// the tracks. The altitude and the time of each position are its <c>ele</c> and <c>time</c>, the time in UTC. The writer
/// writes the properties named after the elements the reader reads, as their text; the <c>time</c> property of a
/// waypoint whose position has no time is written in UTC when it is a <see cref="DateTimeOffset"/>, a
/// <see cref="DateTime"/> or a text that starts with a full date in ISO 8601, and the <c>number</c> when it is a non-negative integer. The
/// data of a position wins over the property of a waypoint. The sensors are written as a <c>TrackPointExtension</c> of
/// version 2 and a Garmin <c>PowerInWatts</c> element (a whole number), and <see cref="GeoFeatureCollection.Properties"/> as the metadata. The values that
/// the schemas do not allow, such as a negative heart rate, the measures, the other properties and columns, and the
/// identifiers are not written. The longitude 180 is written as -180, the same meridian, as the schema excludes it.
/// </para>
/// </remarks>
public static class Gpx
{
    /// <summary>The name of the property that holds the GPX element of a feature: <c>wpt</c>, <c>rte</c> or <c>trk</c>.</summary>
    public const string TypePropertyName = "gpxType";

    private const string TrackPointExtension1Namespace = "http://www.garmin.com/xmlschemas/TrackPointExtension/v1";
    private const string TrackPointExtension2Namespace = "http://www.garmin.com/xmlschemas/TrackPointExtension/v2";
    private const string TrackPointExtensionPrefix = "gpxtpx";
    private const string PowerExtensionNamespace = "http://www.garmin.com/xmlschemas/PowerExtension/v1";
    private const string PowerExtensionPrefix = "gpxpx";
    private const string Gpx11Namespace = "http://www.topografix.com/GPX/1/1";

    // The elements of a TrackPointExtension, in the order of the schema
    private static readonly (string Element, string Column)[] Sensors =
    [
        ("atemp", GeoPositionData.Temperature),
        ("wtemp", GeoPositionData.WaterTemperature),
        ("depth", GeoPositionData.Depth),
        ("hr", GeoPositionData.HeartRate),
        ("cad", GeoPositionData.Cadence),
        ("speed", GeoPositionData.Speed),
        ("course", GeoPositionData.Course),
        ("bearing", GeoPositionData.Bearing),
    ];

    /// <summary>Reads the waypoints, routes and tracks of a GPX document.</summary>
    /// <param name="gpx">The GPX text.</param>
    /// <returns>One feature per waypoint, route and track, in the order of the document.</returns>
    /// <exception cref="FormatException">The text is not valid XML or not GPX.</exception>
    public static GeoFeatureCollection Parse(string gpx)
    {
        ArgumentNullException.ThrowIfNull(gpx);
        using var textReader = new StringReader(gpx);
        using var reader = XmlReader.Create(textReader, XmlElementReader.CreateSettings());
        return ReadDocument(reader);
    }

    /// <summary>Reads the waypoints, routes and tracks of a GPX document.</summary>
    /// <param name="stream">The GPX document. Its encoding is read from the XML declaration, UTF-8 by default. It is left open.</param>
    /// <returns>One feature per waypoint, route and track, in the order of the document.</returns>
    /// <exception cref="FormatException">The document is not valid XML or not GPX.</exception>
    public static GeoFeatureCollection Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using (var reader = XmlStreamReader.Open(stream, XmlElementReader.CreateSettings(), "The document is not valid XML: "))
        {
            return ReadDocument(reader);
        }
    }

    /// <summary>Writes features as a GPX 1.1 document.</summary>
    /// <param name="features">The features: points and lines.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The GPX text.</returns>
    /// <exception cref="ArgumentException">A feature has no geometry, or a polygon or a geometry collection, a position is not finite, a latitude is not from -90 to 90, a longitude is not from -180 to 180, or a text contains a character that XML cannot represent.</exception>
    public static string Format(GeoFeatureCollection features, GpxWriterOptions? options = null)
    {
        using var stream = new MemoryStream();
        Write(features, stream, options);
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Writes features as a GPX 1.1 document, encoded in UTF-8.</summary>
    /// <param name="features">The features: points and lines.</param>
    /// <param name="stream">The stream to write to. It is left open.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentException">A feature has no geometry, or a polygon or a geometry collection, a position is not finite, a latitude is not from -90 to 90, a longitude is not from -180 to 180, or a text contains a character that XML cannot represent.</exception>
    public static void Write(GeoFeatureCollection features, Stream stream, GpxWriterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(stream);
        GeoValidation.EnsureFinite(features, nameof(features));
        EnsureInRange(features, nameof(features));
        options ??= new GpxWriterOptions();

        // Sort the features before writing anything, so an invalid feature leaves the stream untouched
        // The offset is the index of the first position in the data of the positions of the feature
        var waypoints = new List<(GeoPosition Position, GeoFeature Feature, int Offset)>();
        var routes = new List<(GeoLineString Line, GeoFeature Feature, int Offset)>();
        var tracks = new List<(IReadOnlyList<GeoLineString> Segments, GeoFeature Feature)>();
        foreach (var feature in features)
        {
            var type = feature.Properties.TryGetValue(TypePropertyName, out var value) ? GeoPropertyValue.ToText(value) : null;
            switch (feature.Geometry)
            {
                case GeoPoint point:
                    waypoints.Add((point.Position, feature, 0));
                    break;
                case GeoMultiPoint multiPoint:
                    waypoints.AddRange(multiPoint.Positions.Select((position, index) => (position, feature, index)));
                    break;
                case GeoLineString line when type is "trk":
                    tracks.Add(([line], feature));
                    break;
                case GeoLineString line:
                    routes.Add((line, feature, 0));
                    break;
                case GeoMultiLineString multiLine when type is "rte":
                    var offset = 0;
                    foreach (var route in multiLine.LineStrings)
                    {
                        routes.Add((route, feature, offset));
                        offset += route.Positions.Count;
                    }

                    break;
                case GeoMultiLineString multiLine:
                    tracks.Add((multiLine.LineStrings, feature));
                    break;
                case null:
                    throw new ArgumentException("GPX cannot hold a feature without a geometry.", nameof(features));
                default:
                    throw new ArgumentException($"GPX cannot hold a {feature.Geometry.Type}: only points, multi-points, line strings and multi-line strings.", nameof(features));
            }
        }

        // Not all the texts are written: when one has a character that XML cannot represent, writing the document to
        // nowhere tells whether the writer needs it, and throws if it does
        if (HasInvalidText(features, options))
        {
            WriteDocument(Stream.Null);
        }

        WriteDocument(stream);

        void WriteDocument(Stream output)
        {
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                Indent = options.Indented,
                CloseOutput = false,
            };
            using var writer = XmlWriter.Create(output, settings);
            Gpx.WriteDocument(writer, features, waypoints, routes, tracks, options);
        }
    }

    private static bool HasInvalidText(GeoFeatureCollection features, GpxWriterOptions options)
    {
        return IsInvalid(options.Creator)
            || IsInvalid(features.Name)
            || features.Properties.Values.Any(IsInvalidValue)
            || features.Any(feature => feature.Properties.Values.Any(IsInvalidValue) || feature.PositionData?.Texts.Values.Any(texts => texts.Any(IsInvalid)) is true);

        static bool IsInvalidValue(object? value) => !GeoPropertyValue.TryGetNumber(value, out _) && IsInvalid(GeoPropertyValue.ToText(value));

        static bool IsInvalid(string? text)
        {
            for (var i = 0; i < text?.Length; i++)
            {
                if (XmlConvert.IsXmlChar(text[i]))
                    continue;

                if (i + 1 >= text.Length || !XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]))
                    return true;

                i++;
            }

            return false;
        }
    }

    private static void WriteDocument(
        XmlWriter writer,
        GeoFeatureCollection features,
        List<(GeoPosition Position, GeoFeature Feature, int Offset)> waypoints,
        List<(GeoLineString Line, GeoFeature Feature, int Offset)> routes,
        List<(IReadOnlyList<GeoLineString> Segments, GeoFeature Feature)> tracks,
        GpxWriterOptions options)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("gpx", Gpx11Namespace);
        writer.WriteAttributeString("version", "1.1");
        writer.WriteAttributeString("creator", options.Creator);
        if (features.Any(HasSensors))
        {
            writer.WriteAttributeString("xmlns", TrackPointExtensionPrefix, ns: null, TrackPointExtension2Namespace);
        }

        if (features.Any(HasPower))
        {
            writer.WriteAttributeString("xmlns", PowerExtensionPrefix, ns: null, PowerExtensionNamespace);
        }

        WriteMetadata(writer, features);
        foreach (var (position, feature, index) in waypoints)
        {
            WritePoint(writer, "wpt", position, feature.Properties, feature.PositionData, index);
        }

        foreach (var (line, feature, start) in routes)
        {
            writer.WriteStartElement("rte", Gpx11Namespace);
            WriteDescription(writer, feature.Properties);
            for (var i = 0; i < line.Positions.Count; i++)
            {
                WritePoint(writer, "rtept", line.Positions[i], properties: null, feature.PositionData, start + i);
            }

            writer.WriteEndElement();
        }

        foreach (var (segments, feature) in tracks)
        {
            writer.WriteStartElement("trk", Gpx11Namespace);
            WriteDescription(writer, feature.Properties);
            var index = 0;
            foreach (var segment in segments)
            {
                writer.WriteStartElement("trkseg", Gpx11Namespace);
                foreach (var position in segment.Positions)
                {
                    WritePoint(writer, "trkpt", position, properties: null, feature.PositionData, index++);
                }

                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void EnsureInRange(GeoFeatureCollection features, string paramName)
    {
        foreach (var feature in features)
        {
            foreach (var position in feature.Geometry?.GetPositions() ?? [])
            {
                if (Math.Abs(position.Latitude) > 90 || Math.Abs(position.Longitude) > 180)
                    throw new ArgumentException($"GPX cannot hold the position {position}: its latitude must be from -90 to 90 and its longitude from -180 to 180.", paramName);
            }
        }
    }

    private static GeoFeatureCollection ReadDocument(XmlReader reader)
    {
        try
        {
            if (reader.MoveToContent() is not XmlNodeType.Element || reader.LocalName is not "gpx")
                throw new FormatException("The root element of a GPX document must be 'gpx'.");

            // The elements of GPX 1.0 and 1.1 have the same names; the elements of other namespaces are extensions
            var ns = reader.NamespaceURI;
            var collection = new GeoFeatureCollection();
            for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
            {
                switch (reader.NamespaceURI == ns ? reader.LocalName : null)
                {
                    case "metadata":
                        for (var child = MoveToFirstChild(reader); child; child = MoveToNextChild(reader))
                        {
                            if (reader.NamespaceURI == ns && reader.LocalName is "name")
                            {
                                collection.Name = reader.ReadElementContentAsString();
                            }
                            else
                            {
                                ReadMetadata(reader, ns, collection.Properties);
                            }
                        }

                        break;

                    case "name": // GPX 1.0
                        collection.Name = reader.ReadElementContentAsString();
                        break;

                    case "wpt":
                        var properties = CreateProperties("wpt");
                        var data = new GeoPositionDataBuilder();
                        var position = ReadPoint(reader, ns, properties, data);
                        collection.Add(new GeoFeature(new GeoPoint(position), properties) { PositionData = data.Build() });
                        break;

                    case "rte":
                        collection.Add(ReadRoute(reader, ns));
                        break;

                    case "trk":
                        collection.Add(ReadTrack(reader, ns));
                        break;

                    default: // The metadata of GPX 1.0
                        ReadMetadata(reader, ns, collection.Properties);
                        break;
                }
            }

            RemoveLinkWithoutReference(collection.Properties);
            return collection;
        }
        catch (XmlException ex)
        {
            throw new FormatException("The document is not valid XML: " + ex.Message, ex);
        }
    }

    private static Dictionary<string, object?> CreateProperties(string type) => new(StringComparer.Ordinal) { [TypePropertyName] = type };

    private static GeoFeature ReadRoute(XmlReader reader, string ns)
    {
        var properties = CreateProperties("rte");
        var data = new GeoPositionDataBuilder();
        var positions = new List<GeoPosition>();
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            if (reader.NamespaceURI == ns && reader.LocalName is "rtept")
            {
                positions.Add(ReadPoint(reader, ns, properties: null, data));
            }
            else
            {
                ReadDescription(reader, ns, properties);
            }
        }

        RemoveLinkWithoutReference(properties);
        return new GeoFeature(new GeoLineString(positions), properties) { PositionData = data.Build() };
    }

    private static GeoFeature ReadTrack(XmlReader reader, string ns)
    {
        var properties = CreateProperties("trk");
        var data = new GeoPositionDataBuilder();
        var segments = new List<GeoLineString>();
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            if (reader.NamespaceURI == ns && reader.LocalName is "trkseg")
            {
                var positions = new List<GeoPosition>();
                for (var point = MoveToFirstChild(reader); point; point = MoveToNextChild(reader))
                {
                    if (reader.NamespaceURI == ns && reader.LocalName is "trkpt")
                    {
                        positions.Add(ReadPoint(reader, ns, properties: null, data));
                    }
                    else
                    {
                        reader.Skip();
                    }
                }

                segments.Add(new GeoLineString(positions));
            }
            else
            {
                ReadDescription(reader, ns, properties);
            }
        }

        RemoveLinkWithoutReference(properties);
        return new GeoFeature(new GeoMultiLineString(segments), properties) { PositionData = data.Build() };
    }

    // Reads an element of a route or a track other than its points, and skips the elements that are not kept
    private static void ReadDescription(XmlReader reader, string ns, Dictionary<string, object?> properties)
    {
        switch (reader.NamespaceURI == ns ? reader.LocalName : null)
        {
            case "name" or "cmt" or "desc" or "src" or "type":
                var name = reader.LocalName;
                properties[name] = reader.ReadElementContentAsString();
                break;
            case "number":
                properties["number"] = ParseNumber(reader.ReadElementContentAsString(), "number");
                break;
            case "link" or "url" or "urlname":
                ReadLink(reader, ns, properties);
                break;
            default:
                reader.Skip();
                break;
        }
    }

    // Reads a wpt, rtept or trkpt; the properties are null for the points of a route or a track, whose values are all in the data
    private static GeoPosition ReadPoint(XmlReader reader, string ns, Dictionary<string, object?>? properties, GeoPositionDataBuilder data)
    {
        var name = reader.LocalName;
        var latitude = ParseCoordinate(reader.GetAttribute("lat"), name, "lat", 90);
        var longitude = ParseCoordinate(reader.GetAttribute("lon"), name, "lon", 180);
        double? altitude = null;
        DateTimeOffset? time = null;
        Dictionary<string, object?>? links = null;
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            switch (reader.NamespaceURI == ns ? reader.LocalName : null)
            {
                case "ele":
                    var text = reader.ReadElementContentAsString();
                    altitude = string.IsNullOrWhiteSpace(text) ? null : ParseNumber(text, "ele");
                    break;
                case "time":
                    var timeText = reader.ReadElementContentAsString();
                    time = string.IsNullOrWhiteSpace(timeText) ? null : ParseTime(timeText, "time");
                    if (properties is not null && time is not null)
                    {
                        properties["time"] = time;
                    }

                    break;
                case "name" or "cmt" or "desc" or "src" or "sym" or "type" when properties is not null:
                    var property = reader.LocalName;
                    properties[property] = reader.ReadElementContentAsString();
                    break;
                case "name" or "cmt" or "desc" or "src" or "sym" or "type" or "fix":
                    var textName = reader.LocalName;
                    if (ReadOptionalText(reader) is { } textValue)
                    {
                        SetText(textName, textValue);
                    }

                    break;
                case "magvar" or "geoidheight" or "sat" or "hdop" or "vdop" or "pdop" or "ageofdgpsdata" or "dgpsid":
                    var numberName = reader.LocalName;
                    if (ReadOptionalNumber(reader) is { } number)
                    {
                        if (properties is not null)
                        {
                            properties[numberName] = number;
                        }
                        else
                        {
                            data.Set(numberName, number);
                        }
                    }

                    break;
                case "link" or "url" or "urlname":
                    ReadLink(reader, ns, links ??= new(StringComparer.Ordinal));
                    break;
                case "speed": // GPX 1.0
                    data.Set(GeoPositionData.Speed, ReadOptionalNumber(reader));
                    break;
                case "course": // GPX 1.0
                    data.Set(GeoPositionData.Course, ReadOptionalNumber(reader));
                    break;
                case "extensions":
                    ReadExtensions(reader, ns, data);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        if (links is not null)
        {
            RemoveLinkWithoutReference(links);
            foreach (var (linkName, value) in links)
            {
                SetText(linkName, (string)value!);
            }
        }

        data.MoveNext();
        return new GeoPosition(longitude, latitude, altitude) { Time = time };

        void SetText(string key, string value)
        {
            if (properties is not null)
            {
                properties[key] = value;
            }
            else
            {
                data.Set(key, value);
            }
        }
    }

    private static void ReadExtensions(XmlReader reader, string ns, GeoPositionDataBuilder data)
    {
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            switch (reader.LocalName)
            {
                // Several applications, such as Strava, write a power element in the namespace of GPX
                case "power" when reader.NamespaceURI == ns || reader.NamespaceURI.Length is 0:
                case "PowerInWatts" when reader.NamespaceURI is PowerExtensionNamespace:
                    data.Set(GeoPositionData.Power, ReadOptionalNumber(reader));
                    break;

                case "TrackPointExtension" when reader.NamespaceURI is TrackPointExtension1Namespace or TrackPointExtension2Namespace:
                    var extensionNamespace = reader.NamespaceURI;
                    for (var child = MoveToFirstChild(reader); child; child = MoveToNextChild(reader))
                    {
                        var index = reader.NamespaceURI == extensionNamespace ? Array.FindIndex(Sensors, sensor => sensor.Element == reader.LocalName) : -1;
                        if (index >= 0)
                        {
                            data.Set(Sensors[index].Column, ReadOptionalNumber(reader));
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
    }

    // Reads a link (GPX 1.1), a url or a urlname (GPX 1.0). The first link wins.
    private static void ReadLink(XmlReader reader, string ns, IDictionary<string, object?> properties)
    {
        if (reader.LocalName is not "link")
        {
            var name = reader.LocalName is "url" ? "link" : "linkText";
            if (ReadOptionalText(reader) is { } value)
            {
                properties.TryAdd(name, value);
            }

            return;
        }

        var isFirst = reader.GetAttribute("href") is { } reference && properties.TryAdd("link", reference);
        for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
        {
            var name = reader.NamespaceURI != ns || !isFirst ? null : reader.LocalName switch { "text" => "linkText", "type" => "linkType", _ => null };
            if (name is null)
            {
                reader.Skip();
            }
            else if (ReadOptionalText(reader) is { } value)
            {
                properties.TryAdd(name, value);
            }
        }
    }

    // The elements of GPX 1.0 can be in any order, so a urlname without a url is only known at the end
    private static void RemoveLinkWithoutReference(IDictionary<string, object?> properties)
    {
        if (!properties.ContainsKey("link"))
        {
            properties.Remove("linkText");
            properties.Remove("linkType");
        }
    }

    // Reads a child of the metadata element, or of the gpx element in GPX 1.0
    private static void ReadMetadata(XmlReader reader, string ns, IDictionary<string, object?> properties)
    {
        switch (reader.NamespaceURI == ns ? reader.LocalName : null)
        {
            case "desc" or "keywords":
                var name = reader.LocalName;
                SetText(name, ReadOptionalText(reader));
                break;

            case "time":
                if (TryParseTime(ReadOptionalText(reader), out var time))
                {
                    properties["time"] = time;
                }

                break;

            case "author":
                ReadAuthor(reader, ns, properties);
                break;

            case "email": // GPX 1.0
                SetEmail(properties, ReadOptionalText(reader));
                break;

            case "copyright":
                SetText("copyright", reader.GetAttribute("author"));
                for (var found = MoveToFirstChild(reader); found; found = MoveToNextChild(reader))
                {
                    switch (reader.NamespaceURI == ns ? reader.LocalName : null)
                    {
                        case "year":
                            SetText("copyrightYear", ReadOptionalText(reader));
                            break;
                        case "license":
                            SetText("copyrightLicense", ReadOptionalText(reader));
                            break;
                        default:
                            reader.Skip();
                            break;
                    }
                }

                break;

            case "link" or "url" or "urlname":
                ReadLink(reader, ns, properties);
                break;

            default:
                reader.Skip();
                break;
        }

        void SetText(string key, string? value)
        {
            if (value is not null)
            {
                properties[key] = value;
            }
        }
    }

    // The author is an element with a name, an email and a link in GPX 1.1, and a text in GPX 1.0
    private static void ReadAuthor(XmlReader reader, string ns, IDictionary<string, object?> properties)
    {
        var isEmpty = reader.IsEmptyElement;
        reader.Read();
        if (isEmpty)
            return;

        while (reader.NodeType is not XmlNodeType.EndElement)
        {
            if (reader.NodeType is not XmlNodeType.Element)
            {
                if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                {
                    properties.TryAdd("author", reader.Value);
                }

                if (!reader.Read())
                    throw new FormatException("The GPX document ends before the end of an element.");

                continue;
            }

            switch (reader.NamespaceURI == ns ? reader.LocalName : null)
            {
                case "name":
                    if (ReadOptionalText(reader) is { } name)
                    {
                        properties["author"] = name;
                    }

                    break;
                case "email":
                    SetEmail(properties, reader.GetAttribute("id") + "@" + reader.GetAttribute("domain"));
                    reader.Skip();
                    break;
                case "link":
                    if (reader.GetAttribute("href") is { } reference)
                    {
                        properties.TryAdd("authorLink", reference);
                    }

                    reader.Skip();
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        reader.Read();
    }

    private static void SetEmail(IDictionary<string, object?> properties, string? email)
    {
        if (email?.Contains('@', StringComparison.Ordinal) is true)
        {
            properties["authorEmail"] = email;
        }
    }

    private static void WriteMetadata(XmlWriter writer, GeoFeatureCollection features)
    {
        var properties = features.Properties;
        var author = GetText("author");
        var email = GetText("authorEmail");
        var separator = email.AsSpan().LastIndexOf('@');
        var authorLink = GetText("authorLink");
        var hasAuthor = author is not null || separator >= 0 || authorLink is not null;
        var description = GetText("desc");
        var copyright = GetText("copyright");
        var year = GetText("copyrightYear");
        var license = GetText("copyrightLicense");
        var hasCopyright = copyright is not null || year is not null || license is not null;
        var link = GetText("link");
        var time = properties.TryGetValue("time", out var timeValue) ? FormatTime(timeValue) : null;
        var keywords = GetText("keywords");
        if (features.Name is null && description is null && !hasAuthor && !hasCopyright && link is null && time is null && keywords is null)
            return;

        writer.WriteStartElement("metadata", Gpx11Namespace);
        WriteElement(writer, "name", features.Name);
        WriteElement(writer, "desc", description);
        if (hasAuthor)
        {
            writer.WriteStartElement("author", Gpx11Namespace);
            WriteElement(writer, "name", author);
            if (separator >= 0)
            {
                writer.WriteStartElement("email", Gpx11Namespace);
                writer.WriteAttributeString("id", email![..separator]);
                writer.WriteAttributeString("domain", email[(separator + 1)..]);
                writer.WriteEndElement();
            }

            WriteLink(writer, authorLink, text: null, type: null);
            writer.WriteEndElement();
        }

        if (hasCopyright)
        {
            writer.WriteStartElement("copyright", Gpx11Namespace);
            writer.WriteAttributeString("author", copyright ?? "");
            WriteElement(writer, "year", year);
            WriteElement(writer, "license", license);
            writer.WriteEndElement();
        }

        WriteLink(writer, link, GetText("linkText"), GetText("linkType"));
        WriteElement(writer, "time", time);
        WriteElement(writer, "keywords", keywords);
        writer.WriteEndElement();

        string? GetText(string name) => properties.TryGetValue(name, out var value) ? GeoPropertyValue.ToText(value) : null;
    }

    // The elements of a route or a track before its points, in the order of the schema
    private static void WriteDescription(XmlWriter writer, IReadOnlyDictionary<string, object?> properties)
    {
        WriteText(writer, properties, "name");
        WriteText(writer, properties, "cmt");
        WriteText(writer, properties, "desc");
        WriteText(writer, properties, "src");
        WriteLink(writer, GetPropertyText(properties, "link"), GetPropertyText(properties, "linkText"), GetPropertyText(properties, "linkType"));
        if (properties.TryGetValue("number", out var value) && FormatNumber(value) is { } number)
        {
            writer.WriteElementString("number", Gpx11Namespace, number);
        }

        WriteText(writer, properties, "type");
    }

    // Writes a wpt, rtept or trkpt, in the order of the schema; the properties are null for the points of a route or a track
    private static void WritePoint(XmlWriter writer, string elementName, GeoPosition position, IReadOnlyDictionary<string, object?>? properties, GeoPositionData? data, int index)
    {
        writer.WriteStartElement(elementName, Gpx11Namespace);
        WriteCoordinates(writer, position);
        if (position.Time is null && properties is not null && properties.TryGetValue("time", out var value))
        {
            WriteElement(writer, "time", FormatTime(value));
        }

        if (properties is not null || data is not null)
        {
            WritePointData(writer, properties, data, index);
        }

        writer.WriteEndElement();
    }

    private static void WritePointData(XmlWriter writer, IReadOnlyDictionary<string, object?>? properties, GeoPositionData? data, int index)
    {
        WriteElement(writer, "magvar", FormatDegrees(GetNumber("magvar"), isMaximumIncluded: false));
        WriteElement(writer, "geoidheight", FormatFinite(GetNumber("geoidheight")));
        WriteElement(writer, "name", GetText("name"));
        WriteElement(writer, "cmt", GetText("cmt"));
        WriteElement(writer, "desc", GetText("desc"));
        WriteElement(writer, "src", GetText("src"));

        // The text and the type of a link belong to its reference
        var isLinkInData = data?.GetText("link", index) is not null;
        var linkProperties = isLinkInData ? null : properties;
        WriteLink(writer, GetText("link"), data?.GetText("linkText", index) ?? GetPropertyText(linkProperties, "linkText"), data?.GetText("linkType", index) ?? GetPropertyText(linkProperties, "linkType"));
        WriteElement(writer, "sym", GetText("sym"));
        WriteElement(writer, "type", GetText("type"));
        WriteElement(writer, "fix", GetText("fix") is "none" or "2d" or "3d" or "dgps" or "pps" ? GetText("fix") : null);
        WriteElement(writer, "sat", FormatNumber(GetNumber("sat")));
        WriteElement(writer, "hdop", FormatFinite(GetNumber("hdop")));
        WriteElement(writer, "vdop", FormatFinite(GetNumber("vdop")));
        WriteElement(writer, "pdop", FormatFinite(GetNumber("pdop")));
        WriteElement(writer, "ageofdgpsdata", FormatFinite(GetNumber("ageofdgpsdata")));
        WriteElement(writer, "dgpsid", GetNumber("dgpsid") is <= 1023 and var station ? FormatNumber(station) : null);
        if (data is not null)
        {
            WriteExtensions(writer, data, index);
        }

        string? GetText(string name) => data?.GetText(name, index) ?? GetPropertyText(properties, name);

        double? GetNumber(string name)
        {
            if (data?.GetNumber(name, index) is { } number)
                return number;

            if (properties is null || !properties.TryGetValue(name, out var property))
                return null;

            return GeoPropertyValue.TryGetNumber(property, out var result) ? result : null;
        }
    }

    private static void WriteExtensions(XmlWriter writer, GeoPositionData data, int index)
    {
        var power = FormatPower(data, index);
        var hasSensors = HasSensors(data, index);
        if (power is null && !hasSensors)
            return;

        writer.WriteStartElement("extensions", Gpx11Namespace);
        if (power is not null)
        {
            // The schema does not allow elements of the namespace of GPX in the extensions
            writer.WriteElementString(PowerExtensionPrefix, "PowerInWatts", PowerExtensionNamespace, power);
        }

        if (hasSensors)
        {
            writer.WriteStartElement(TrackPointExtensionPrefix, "TrackPointExtension", TrackPointExtension2Namespace);
            foreach (var (element, column) in Sensors)
            {
                if (FormatSensor(column, data.GetNumber(column, index)) is { } text)
                {
                    writer.WriteElementString(TrackPointExtensionPrefix, element, TrackPointExtension2Namespace, text);
                }
            }

            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    // An unsigned short in the schema of the extension
    private static string? FormatPower(GeoPositionData data, int index) => FormatInteger(data.GetNumber(GeoPositionData.Power, index), 0, ushort.MaxValue);

    private static bool HasPower(GeoFeature feature)
    {
        if (feature.PositionData is not { } data)
            return false;

        for (var i = 0; i < data.Count; i++)
        {
            if (FormatPower(data, i) is not null)
                return true;
        }

        return false;
    }

    private static bool HasSensors(GeoFeature feature)
    {
        if (feature.PositionData is not { } data)
            return false;

        for (var i = 0; i < data.Count; i++)
        {
            if (HasSensors(data, i))
                return true;
        }

        return false;
    }

    private static bool HasSensors(GeoPositionData data, int index)
    {
        foreach (var (_, column) in Sensors)
        {
            if (FormatSensor(column, data.GetNumber(column, index)) is not null)
                return true;
        }

        return false;
    }

    // The heart rate and the cadence are integers in the schema
    private static string? FormatSensor(string column, double? value) => column switch
    {
        GeoPositionData.HeartRate => FormatInteger(value, 1, 255),
        GeoPositionData.Cadence => FormatInteger(value, 0, 254),
        GeoPositionData.Course or GeoPositionData.Bearing => FormatDegrees(value, isMaximumIncluded: true),
        _ => FormatFinite(value),
    };

    private static string? FormatInteger(double? value, int minimum, int maximum)
    {
        if (value is not { } number)
            return null;

        var rounded = Math.Round(number, MidpointRounding.AwayFromZero);
        return rounded >= minimum && rounded <= maximum ? ((int)rounded).ToString(CultureInfo.InvariantCulture) : null;
    }

    private static string? FormatDegrees(double? value, bool isMaximumIncluded) => value >= 0 && (value < 360 || (isMaximumIncluded && value <= 360)) ? FormatFinite(value) : null;

    private static string? FormatFinite(double? value) => value is { } number && double.IsFinite(number) ? FormatDecimal(number) : null;

    /// <summary>Formats a number as an <c>xsd:decimal</c>, which has no exponent, with the digits that read back as the same number.</summary>
    private static string FormatDecimal(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        var exponentIndex = text.IndexOf('E', StringComparison.Ordinal);
        if (exponentIndex < 0)
            return text;

        var exponent = int.Parse(text.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var sign = text[0] is '-' ? "-" : "";
        var mantissa = text.AsSpan(sign.Length, exponentIndex - sign.Length);
        var pointIndex = mantissa.IndexOf('.');
        var digits = pointIndex < 0 ? mantissa.ToString() : string.Concat(mantissa[..pointIndex], mantissa[(pointIndex + 1)..]);

        // The number of digits before the decimal point
        var integerDigits = (pointIndex < 0 ? mantissa.Length : pointIndex) + exponent;
        if (integerDigits <= 0)
            return sign + "0." + new string('0', -integerDigits) + digits;

        if (integerDigits >= digits.Length)
            return sign + digits + new string('0', integerDigits - digits.Length);

        return sign + digits[..integerDigits] + "." + digits[integerDigits..];
    }

    // The attributes and the ele and time elements, which come first in the schema
    private static void WriteCoordinates(XmlWriter writer, GeoPosition position)
    {
        // The longitudes of the schema are less than 180: -180 is the same meridian
        writer.WriteAttributeString("lat", FormatDecimal(position.Latitude));
        writer.WriteAttributeString("lon", FormatDecimal(position.Longitude == 180 ? -180 : position.Longitude));
        if (position.Altitude is { } altitude)
        {
            writer.WriteElementString("ele", Gpx11Namespace, FormatDecimal(altitude));
        }

        if (position.Time is { } time)
        {
            writer.WriteElementString("time", Gpx11Namespace, FormatTime(time.UtcDateTime));
        }
    }

    private static void WriteLink(XmlWriter writer, string? reference, string? text, string? type)
    {
        if (reference is null)
            return;

        writer.WriteStartElement("link", Gpx11Namespace);
        writer.WriteAttributeString("href", reference);
        WriteElement(writer, "text", text);
        WriteElement(writer, "type", type);
        writer.WriteEndElement();
    }

    private static void WriteElement(XmlWriter writer, string name, string? text)
    {
        if (text is not null)
        {
            // The reader ignores a text of white space only, so it is written as it is read back
            writer.WriteElementString(name, Gpx11Namespace, text.AsSpan().ContainsAnyExcept(" \t\r\n") ? text : "");
        }
    }

    private static void WriteText(XmlWriter writer, IReadOnlyDictionary<string, object?> properties, string name) => WriteElement(writer, name, GetPropertyText(properties, name));

    private static string? GetPropertyText(IReadOnlyDictionary<string, object?>? properties, string name) => properties is not null && properties.TryGetValue(name, out var value) ? GeoPropertyValue.ToText(value) : null;

    private static string? FormatTime(object? value)
    {
        DateTime? utc = value switch
        {
            DateTimeOffset dateTimeOffset => dateTimeOffset.UtcDateTime,
            DateTime { Kind: DateTimeKind.Local } dateTime => dateTime.ToUniversalTime(),
            DateTime dateTime => dateTime,

            // Not the text of a number: 12.5 is not a day of the current month
            string or JsonElement { ValueKind: JsonValueKind.String } or JsonValue or DateOnly when IsoDateTime.TryParse(GeoPropertyValue.ToText(value), out var parsed) => parsed.UtcDateTime,
            _ => null,
        };

        return utc is { } value2 ? FormatTime(value2) : null;
    }

    private static string FormatTime(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    // The number of a route or a track is a non-negative integer
    private static string? FormatNumber(object? value)
    {
        if (GeoPropertyValue.TryGetNumber(value, out var number))
            return number is >= 0 and < 1e18 && Math.Floor(number) == number ? ((ulong)number).ToString(CultureInfo.InvariantCulture) : null;

        return GeoPropertyValue.ToText(value) is { } text && ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed.ToString(CultureInfo.InvariantCulture) : null;
    }
}
