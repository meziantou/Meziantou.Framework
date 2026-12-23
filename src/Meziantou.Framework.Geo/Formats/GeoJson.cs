using System.Buffers;
using System.Collections;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.Geo.Internals;

namespace Meziantou.Framework.Geo;

/// <summary>Reads and writes GeoJSON (RFC 7946): a <c>FeatureCollection</c>, a <c>Feature</c> or a geometry.</summary>
/// <remarks>
/// <para>
/// The reader keeps the altitudes, ignores the <c>bbox</c> and the foreign members, except the <c>name</c> of a
/// <c>FeatureCollection</c>, which becomes <see cref="GeoFeatureCollection.Name"/>. The properties are a
/// <see cref="string"/>, a <see cref="double"/>, a <see cref="bool"/>, <see langword="null"/>, or a
/// <see cref="JsonElement"/> for an object or an array. A numeric <c>id</c> becomes its JSON text.
/// </para>
/// <para>
/// The writer writes the identifiers as strings, the numbers as JSON numbers (<see langword="null"/> when they are not
/// finite), a <see cref="JsonElement"/> or a <see cref="JsonNode"/> as it is, a dictionary as an object, a collection as
/// an array, and the other values as their text. It closes the rings of the polygons, and keeps their direction unless
/// <see cref="GeoJsonWriterOptions.FollowRightHandRule"/> is set.
/// </para>
/// </remarks>
public static class GeoJson
{
    // The writer keeps what it writes in memory until it is flushed
    private const int FlushThreshold = 64 * 1024;

    /// <summary>Reads the features of a GeoJSON document.</summary>
    /// <param name="json">The GeoJSON text.</param>
    /// <returns>The features of a <c>FeatureCollection</c>, the feature of a <c>Feature</c>, or a feature without properties for a geometry.</returns>
    /// <exception cref="FormatException">The text is not valid JSON or not GeoJSON.</exception>
    public static GeoFeatureCollection Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = ParseText(json);
            return ReadFeatures(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new FormatException("The text is not valid JSON: " + ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            // A string with an escaped unpaired surrogate ("\ud800"), which a .NET string cannot be read from
            throw new FormatException("The JSON text contains a string that is not valid UTF-16: " + ex.Message, ex);
        }
    }

    /// <summary>Reads the features of a GeoJSON document.</summary>
    /// <param name="utf8Json">The GeoJSON document, encoded in UTF-8. It is left open.</param>
    /// <returns>The features of a <c>FeatureCollection</c>, the feature of a <c>Feature</c>, or a feature without properties for a geometry.</returns>
    /// <exception cref="FormatException">The document is not valid JSON or not GeoJSON.</exception>
    public static GeoFeatureCollection Read(Stream utf8Json)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            return ReadFeatures(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new FormatException("The document is not valid JSON: " + ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            // A string with an escaped unpaired surrogate ("\ud800"), which a .NET string cannot be read from
            throw new FormatException("The JSON text contains a string that is not valid UTF-16: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// Reads the features of a GeoJSON document one at a time, with bounded memory: the features of a
    /// <c>FeatureCollection</c> are returned as soon as they are read, and only the feature being read is kept in memory.
    /// </summary>
    /// <param name="utf8Json">The GeoJSON document, encoded in UTF-8. It is read as the features are enumerated, and left open.</param>
    /// <param name="cancellationToken">The token to cancel the reading.</param>
    /// <returns>
    /// The features of a <c>FeatureCollection</c>, the feature of a <c>Feature</c>, or a feature without properties for a
    /// geometry. A document that is not a <c>FeatureCollection</c> is read whole before its feature is returned.
    /// </returns>
    /// <exception cref="FormatException">The document is not valid JSON or not GeoJSON. The features read before the error are returned first.</exception>
    /// <remarks>
    /// The <c>name</c> of the collection is not returned: use <see cref="Read"/> to get it. The members of the collection
    /// can be in any order: when the <c>type</c> follows the <c>features</c> array and is not <c>FeatureCollection</c>,
    /// the enumeration throws a <see cref="FormatException"/> once the features are returned.
    /// </remarks>
    public static IAsyncEnumerable<GeoFeature> ReadFeaturesAsync(Stream utf8Json, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        return GeoJsonStreamReader.ReadAsync(utf8Json, cancellationToken);
    }

    /// <summary>Reads a GeoJSON geometry, such as <c>{"type":"Point","coordinates":[2.35,48.86]}</c>.</summary>
    /// <param name="json">The GeoJSON text of a geometry.</param>
    /// <returns>The geometry.</returns>
    /// <exception cref="FormatException">The text is not valid JSON or not a GeoJSON geometry.</exception>
    public static GeoGeometry ParseGeometry(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = ParseText(json);
            return ReadGeometry(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new FormatException("The text is not valid JSON: " + ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            // A string with an escaped unpaired surrogate ("\ud800"), which a .NET string cannot be read from
            throw new FormatException("The JSON text contains a string that is not valid UTF-16: " + ex.Message, ex);
        }
    }

    /// <summary>Writes features as a GeoJSON <c>FeatureCollection</c>.</summary>
    /// <param name="features">The features.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The GeoJSON text.</returns>
    /// <exception cref="ArgumentException">A position is not finite.</exception>
    public static string Format(GeoFeatureCollection features, GeoJsonWriterOptions? options = null)
    {
        using var stream = new MemoryStream();
        Write(features, stream, options);
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Writes features as a GeoJSON <c>FeatureCollection</c>, encoded in UTF-8.</summary>
    /// <param name="features">The features.</param>
    /// <param name="utf8Json">The stream to write to. It is left open.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentException">A position is not finite.</exception>
    public static void Write(GeoFeatureCollection features, Stream utf8Json, GeoJsonWriterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(utf8Json);
        GeoValidation.EnsureFinite(features, nameof(features));
        options ??= new GeoJsonWriterOptions();
        using var writer = new Utf8JsonWriter(utf8Json, CreateWriterOptions(options));
        WriteFeatures(writer, features, options);
    }

    /// <summary>Writes a geometry as GeoJSON.</summary>
    /// <param name="geometry">The geometry.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The GeoJSON text of the geometry.</returns>
    /// <exception cref="ArgumentException">A position is not finite.</exception>
    public static string FormatGeometry(GeoGeometry geometry, GeoJsonWriterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        GeoValidation.EnsureFinite(geometry, nameof(geometry));
        options ??= new GeoJsonWriterOptions();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, CreateWriterOptions(options)))
        {
            WriteGeometry(writer, geometry, options);
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>
    /// Parses a JSON text, which can start with a byte order mark, as the documents read from a stream; an unpaired
    /// surrogate, which UTF-8 cannot encode, makes it invalid.
    /// </summary>
    internal static JsonDocument ParseText(string json)
    {
        try
        {
            return JsonDocument.Parse(json.AsMemory(json is ['\uFEFF', ..] ? 1 : 0));
        }
        catch (ArgumentException ex) when (ex.InnerException is EncoderFallbackException)
        {
            throw new FormatException("The text contains an unpaired surrogate character, which JSON cannot represent.", ex);
        }
    }

    // The text of a file: only the characters JSON requires are escaped, so the names in other scripts stay readable
    private static JsonWriterOptions CreateWriterOptions(GeoJsonWriterOptions options) => new() { Indented = options.Indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Creates a writer of JSON on a single line.</summary>
    internal static Utf8JsonWriter CreateWriter(IBufferWriter<byte> buffer) => new(buffer, CreateWriterOptions(new GeoJsonWriterOptions()));

    /// <summary>Reads the features of a GeoJSON document.</summary>
    internal static GeoFeatureCollection ReadFeatures(JsonElement root)
    {
        switch (GetType(root))
        {
            case "FeatureCollection":
                if (!TryGetMember(root, "features", out var features) || features.ValueKind is not JsonValueKind.Array)
                    throw new FormatException("A FeatureCollection must have a 'features' array.");

                var collection = new GeoFeatureCollection(features.EnumerateArray().Select(ReadFeature));
                if (TryGetMember(root, "name", out var name) && name.ValueKind is JsonValueKind.String)
                {
                    collection.Name = name.GetString();
                }

                return collection;

            case "Feature":
                return [ReadFeature(root)];

            default:
                return [new GeoFeature(ReadGeometry(root))];
        }
    }

    /// <summary>Reads a GeoJSON feature.</summary>
    internal static GeoFeature ReadFeature(JsonElement element)
    {
        if (GetType(element) is not "Feature")
            throw new FormatException("The items of a FeatureCollection must be features.");

        var geometry = TryGetMember(element, "geometry", out var geometryElement) && geometryElement.ValueKind is not JsonValueKind.Null ? ReadGeometry(geometryElement) : null;
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (TryGetMember(element, "properties", out var propertiesElement) && propertiesElement.ValueKind is JsonValueKind.Object)
        {
            foreach (var property in propertiesElement.EnumerateObject())
            {
                properties[property.Name] = ReadValue(property.Value);
            }
        }

        return new GeoFeature(geometry, properties, TryGetMember(element, "id", out var id) ? ReadId(id) : null);
    }

    /// <summary>
    /// Gets a member of an object. A name with an escaped unpaired surrogate (<c>"\ud800"</c>) is not one of the members
    /// of GeoJSON: <see cref="JsonElement.TryGetProperty(string, out JsonElement)"/> throws when it compares such a name of
    /// the length of the member, which is skipped instead, as the streaming reader does (fuzz regression).
    /// </summary>
    internal static bool TryGetMember(JsonElement element, string name, out JsonElement value)
    {
        try
        {
            return element.TryGetProperty(name, out value);
        }
        catch (InvalidOperationException)
        {
        }

        // The last member of the name wins, as for TryGetProperty
        value = default;
        var found = false;
        foreach (var property in element.EnumerateObject())
        {
            if (GeoJsonStreamReader.NameEquals(property, name))
            {
                value = property.Value;
                found = true;
            }
        }

        return found;
    }

    /// <summary>Reads an identifier: a string, or the JSON text of a number.</summary>
    internal static string? ReadId(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.String => id.GetString(),
        JsonValueKind.Number => id.GetRawText(),
        _ => null,
    };

    /// <summary>Reads the value of a property.</summary>
    internal static object? ReadValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => ValidateStrings(value).Clone(),
    };

    // Reads every string and property name of an object or an array: GetString throws an InvalidOperationException, which
    // the readers report as a FormatException, for an escaped unpaired surrogate ("\ud800"), as it does for a string property
    private static JsonElement ValidateStrings(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    _ = property.Name;
                    ValidateStrings(property.Value);
                }

                break;

            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    ValidateStrings(item);
                }

                break;

            case JsonValueKind.String:
                _ = value.GetString();
                break;
        }

        return value;
    }

    /// <summary>Reads a GeoJSON geometry.</summary>
    internal static GeoGeometry ReadGeometry(JsonElement element)
    {
        var type = GetType(element);
        if (type is "GeometryCollection")
        {
            if (!TryGetMember(element, "geometries", out var geometries) || geometries.ValueKind is not JsonValueKind.Array)
                throw new FormatException("A GeometryCollection must have a 'geometries' array.");

            return new GeoGeometryCollection([.. geometries.EnumerateArray().Select(ReadGeometry)]);
        }

        if (!TryGetMember(element, "coordinates", out var coordinates) || coordinates.ValueKind is not JsonValueKind.Array)
            throw new FormatException($"A {type} must have a 'coordinates' array.");

        return type switch
        {
            "Point" => new GeoPoint(ReadPosition(coordinates)),
            "MultiPoint" => new GeoMultiPoint(ReadPositions(coordinates)),
            "LineString" => GeoLineString.FromOwnedArray(ReadPositions(coordinates)),
            "MultiLineString" => new GeoMultiLineString([.. ReadArray(coordinates).Select(line => GeoLineString.FromOwnedArray(ReadPositions(line)))]),
            "Polygon" => ReadPolygon(coordinates),
            "MultiPolygon" => new GeoMultiPolygon([.. ReadArray(coordinates).Select(ReadPolygon)]),
            _ => throw new FormatException($"'{type}' is not a GeoJSON type."),
        };
    }

    private static GeoPolygon ReadPolygon(JsonElement rings)
    {
        var enumerator = ReadArray(rings);
        var result = new GeoPosition[rings.GetArrayLength()][];
        var index = 0;
        foreach (var ring in enumerator)
        {
            result[index++] = ReadPositions(ring);
        }

        return GeoPolygon.FromOwnedArrays(result);
    }

    // The positions are read in an array of the length of the JSON array: no list to grow, no copy
    private static GeoPosition[] ReadPositions(JsonElement positions)
    {
        var enumerator = ReadArray(positions);
        var result = new GeoPosition[positions.GetArrayLength()];
        var index = 0;
        foreach (var position in enumerator)
        {
            result[index++] = ReadPosition(position);
        }

        return result;
    }

    private static JsonElement.ArrayEnumerator ReadArray(JsonElement element)
    {
        if (element.ValueKind is not JsonValueKind.Array)
            throw new FormatException("The coordinates of a GeoJSON geometry must be nested arrays.");

        return element.EnumerateArray();
    }

    // A position is [longitude, latitude], possibly followed by an altitude; the other values are ignored
    private static GeoPosition ReadPosition(JsonElement position)
    {
        if (position.ValueKind is not JsonValueKind.Array)
            throw new FormatException("A GeoJSON position must be an array of at least two numbers.");

        var length = position.GetArrayLength();
        if (length < 2)
            throw new FormatException("A GeoJSON position must be an array of at least two numbers.");

        var longitude = position[0];
        var latitude = position[1];
        if (longitude.ValueKind is not JsonValueKind.Number || latitude.ValueKind is not JsonValueKind.Number)
            throw new FormatException("A GeoJSON position must be an array of at least two numbers.");

        // The altitude is read first, as it always was: the error of a coordinate that is too large is the same
        double? altitude = null;
        if (length > 2)
        {
            var value = position[2];
            if (value.ValueKind is JsonValueKind.Number)
            {
                altitude = ReadCoordinate(value);
            }
        }

        return new GeoPosition(ReadCoordinate(longitude), ReadCoordinate(latitude), altitude);
    }

    /// <summary>Reads a coordinate: a number too large for a <see cref="double"/>, such as <c>1e999</c>, is invalid.</summary>
    internal static double ReadCoordinate(JsonElement number)
    {
        var value = number.GetDouble();
        if (!double.IsFinite(value))
            throw new FormatException($"The coordinate {number.GetRawText()} is too large.");

        return value;
    }

    private static string GetType(JsonElement element)
    {
        if (element.ValueKind is not JsonValueKind.Object || !TryGetMember(element, "type", out var type) || type.ValueKind is not JsonValueKind.String)
            throw new FormatException("A GeoJSON object must have a 'type' member.");

        return type.GetString()!;
    }

    private static void WriteFeatures(Utf8JsonWriter writer, GeoFeatureCollection features, GeoJsonWriterOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "FeatureCollection");
        if (features.Name is not null)
        {
            writer.WriteString("name", features.Name);
        }

        if (options.WriteBoundingBoxes && features.GetBounds() is { } bounds)
        {
            WriteBounds(writer, bounds, GeoPositionSpans.GetAltitudeRange(features));
        }

        writer.WriteStartArray("features");
        foreach (var feature in features)
        {
            WriteFeature(writer, feature, options);
            FlushLargeBuffer(writer);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>Writes the pending data to the stream when there is much of it, so that a document is not kept whole in memory.</summary>
    internal static void FlushLargeBuffer(Utf8JsonWriter writer)
    {
        if (writer.BytesPending > FlushThreshold)
        {
            writer.Flush();
        }
    }

    /// <summary>Writes a feature.</summary>
    internal static void WriteFeature(Utf8JsonWriter writer, GeoFeature feature, GeoJsonWriterOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "Feature");
        if (feature.Id is not null)
        {
            writer.WriteString("id", feature.Id);
        }

        if (options.WriteBoundingBoxes && feature.Geometry?.GetBounds() is { } featureBounds)
        {
            WriteBounds(writer, featureBounds, GeoPositionSpans.GetAltitudeRange(feature.Geometry));
        }

        writer.WritePropertyName("geometry");
        if (feature.Geometry is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            WriteGeometry(writer, feature.Geometry, options);
        }

        writer.WriteStartObject("properties");
        foreach (var (name, value) in feature.Properties)
        {
            writer.WritePropertyName(name);
            WriteValue(writer, value);
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteGeometry(Utf8JsonWriter writer, GeoGeometry geometry, GeoJsonWriterOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("type", geometry.Type.ToString());
        if (options.WriteBoundingBoxes && geometry.GetBounds() is { } bounds)
        {
            WriteBounds(writer, bounds, GeoPositionSpans.GetAltitudeRange(geometry));
        }

        if (geometry is GeoGeometryCollection collection)
        {
            writer.WriteStartArray("geometries");
            foreach (var item in collection.Geometries)
            {
                WriteGeometry(writer, item, options);
            }

            writer.WriteEndArray();
        }
        else
        {
            writer.WritePropertyName("coordinates");
            switch (geometry)
            {
                case GeoPoint point:
                    WritePosition(writer, point.Position);
                    break;
                case GeoMultiPoint multiPoint:
                    WritePositions(writer, multiPoint.PositionArray);
                    break;
                case GeoLineString lineString:
                    WritePositions(writer, lineString.PositionArray);
                    break;
                case GeoMultiLineString multiLineString:
                    writer.WriteStartArray();
                    foreach (var line in multiLineString.LineStrings)
                    {
                        WritePositions(writer, line.PositionArray);
                    }

                    writer.WriteEndArray();
                    break;
                case GeoPolygon polygon:
                    WritePolygon(writer, polygon, options);
                    break;
                case GeoMultiPolygon multiPolygon:
                    writer.WriteStartArray();
                    foreach (var item in multiPolygon.Polygons)
                    {
                        WritePolygon(writer, item, options);
                    }

                    writer.WriteEndArray();
                    break;
            }
        }

        writer.WriteEndObject();
    }

    private static void WritePolygon(Utf8JsonWriter writer, GeoPolygon polygon, GeoJsonWriterOptions options)
    {
        writer.WriteStartArray();
        for (var i = 0; i < polygon.RingArrays.Length; i++)
        {
            // The first and last positions of a ring must be the same (RFC 7946, section 3.1.6)
            var ring = GeoRings.Close(polygon.RingArrays[i]);
            WritePositions(writer, options.FollowRightHandRule ? GeoRings.Orient(ring, counterClockwise: i is 0) : ring);
        }

        writer.WriteEndArray();
    }

    private static void WritePositions(Utf8JsonWriter writer, GeoPosition[] positions)
    {
        writer.WriteStartArray();

        foreach (ref readonly var position in positions.AsSpan())
        {
            WritePosition(writer, position);
        }

        writer.WriteEndArray();
    }

    private static void WritePosition(Utf8JsonWriter writer, in GeoPosition position)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(position.Longitude);
        writer.WriteNumberValue(position.Latitude);
        if (position.Altitude is { } value)
        {
            writer.WriteNumberValue(value);
        }

        writer.WriteEndArray();
    }

    // The altitudes are a dimension of the box when a position has one (RFC 7946, section 5)
    private static void WriteBounds(Utf8JsonWriter writer, GeoBounds bounds, (double Minimum, double Maximum)? altitudes)
    {
        writer.WriteStartArray("bbox");
        writer.WriteNumberValue(bounds.West);
        writer.WriteNumberValue(bounds.South);
        if (altitudes is { } lowest)
        {
            writer.WriteNumberValue(lowest.Minimum);
        }

        writer.WriteNumberValue(bounds.East);
        writer.WriteNumberValue(bounds.North);
        if (altitudes is { } highest)
        {
            writer.WriteNumberValue(highest.Maximum);
        }

        writer.WriteEndArray();
    }

    /// <summary>Writes the value of a property.</summary>
    internal static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null or JsonElement { ValueKind: JsonValueKind.Undefined }:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool boolean:
                writer.WriteBooleanValue(boolean);
                break;
            case JsonElement element:
                element.WriteTo(writer);
                break;
            case JsonNode node:
                node.WriteTo(writer);
                break;
            case var _ when GeoPropertyValue.TryGetFiniteDecimalFloatingPointText(value, out var decimalText):
                // All the digits of a Decimal32, Decimal64 or Decimal128, even beyond the range of a double
                writer.WriteRawValue(decimalText);
                break;
            case var _ when GeoPropertyValue.TryGetNumber(value, out var number):
                if (double.IsFinite(number))
                {
                    if (value is decimal decimalValue)
                    {
                        writer.WriteNumberValue(decimalValue);
                    }
                    else if (value is long or int or short or sbyte or byte or ulong or uint or ushort)
                    {
                        writer.WriteRawValue(GeoPropertyValue.ToText(value)!);
                    }
                    else
                    {
                        writer.WriteNumberValue(number);
                    }
                }
                else
                {
                    writer.WriteNullValue();
                }

                break;
            case IEnumerable<KeyValuePair<string, object?>> dictionary:
                writer.WriteStartObject();
                foreach (var (name, item) in dictionary)
                {
                    writer.WritePropertyName(name);
                    WriteValue(writer, item);
                }

                writer.WriteEndObject();
                break;
            case IDictionary dictionary:
                // Dictionary<string, int> is not an IEnumerable<KeyValuePair<string, object?>>, as KeyValuePair is a structure
                writer.WriteStartObject();
                foreach (DictionaryEntry entry in dictionary)
                {
                    writer.WritePropertyName(GeoPropertyValue.ToText(entry.Key) ?? "");
                    WriteValue(writer, entry.Value);
                }

                writer.WriteEndObject();
                break;
            case IEnumerable items:
                writer.WriteStartArray();
                foreach (var item in items)
                {
                    WriteValue(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                writer.WriteStringValue(GeoPropertyValue.ToText(value));
                break;
        }
    }
}
