using System.Buffers;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Geo.Internals;

namespace Meziantou.Framework.Geo;

/// <summary>Reads and writes GeoJSON text sequences (RFC 8142) and newline-delimited GeoJSON (GeoJSONL, NDJSON): a feature per record.</summary>
/// <remarks>
/// <para>
/// The readers detect the format. When the first character that is not white space is a record separator (U+001E), each
/// record starts with one, and can span several lines. Otherwise, each line that is not blank is a record. A record is a
/// <c>Feature</c>, a geometry, or a <c>FeatureCollection</c>, whose features are returned one after the other and whose
/// <c>name</c> is ignored. The records are read as <see cref="GeoJson"/> reads a document.
/// </para>
/// <para>
/// The writers write a feature per line, as <see cref="GeoJson"/> does. The
/// <see cref="GeoFeatureCollection.Name"/> is not written, as a sequence has no place for it.
/// </para>
/// </remarks>
public static class GeoJsonSequence
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Reads the features of a GeoJSON sequence.</summary>
    /// <param name="text">The text of the sequence.</param>
    /// <returns>The features of the records.</returns>
    /// <exception cref="FormatException">A record is not valid JSON or not GeoJSON.</exception>
    public static GeoFeatureCollection Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] data;
        try
        {
            data = StrictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new FormatException("The text contains an unpaired surrogate character, which JSON cannot represent.", ex);
        }

        return GeoJsonSequenceReader.Read(data);
    }

    /// <summary>Reads the features of a GeoJSON sequence.</summary>
    /// <param name="utf8Json">The sequence, encoded in UTF-8. It is left open.</param>
    /// <returns>The features of the records.</returns>
    /// <exception cref="FormatException">A record is not valid JSON or not GeoJSON.</exception>
    public static GeoFeatureCollection Read(Stream utf8Json)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        using var memory = new MemoryStream();
        utf8Json.CopyTo(memory);
        return GeoJsonSequenceReader.Read(memory.GetBuffer().AsMemory(0, (int)memory.Length));
    }

    /// <summary>Reads the features of a GeoJSON sequence one at a time, with bounded memory: only the record being read is kept in memory.</summary>
    /// <param name="utf8Json">The sequence, encoded in UTF-8. It is read as the features are enumerated, and left open.</param>
    /// <param name="cancellationToken">The token to cancel the reading.</param>
    /// <returns>The features of the records.</returns>
    /// <exception cref="FormatException">A record is not valid JSON or not GeoJSON. The features of the records before it are returned first.</exception>
    public static IAsyncEnumerable<GeoFeature> ReadFeaturesAsync(Stream utf8Json, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        return GeoJsonSequenceReader.ReadAsync(utf8Json, cancellationToken);
    }

    /// <summary>Writes features as a GeoJSON sequence.</summary>
    /// <param name="features">The features.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The text of the sequence.</returns>
    /// <exception cref="ArgumentException">A position is not finite.</exception>
    public static string Format(GeoFeatureCollection features, GeoJsonSequenceWriterOptions? options = null)
    {
        using var stream = new MemoryStream();
        Write(features, stream, options);
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Writes features as a GeoJSON sequence, encoded in UTF-8.</summary>
    /// <param name="features">The features.</param>
    /// <param name="utf8Json">The stream to write to. It is left open.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentException">A position is not finite.</exception>
    public static void Write(GeoFeatureCollection features, Stream utf8Json, GeoJsonSequenceWriterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(utf8Json);
        GeoValidation.EnsureFinite(features, nameof(features));
        options ??= new GeoJsonSequenceWriterOptions();
        var geoJsonOptions = CreateGeoJsonOptions(options);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = GeoJson.CreateWriter(buffer);
        foreach (var feature in features)
        {
            WriteRecord(feature, buffer, writer, options, geoJsonOptions);
            utf8Json.Write(buffer.WrittenSpan);
        }
    }

    /// <summary>Writes features as a GeoJSON sequence, encoded in UTF-8, one at a time, with bounded memory.</summary>
    /// <param name="features">The features, such as the ones a <c>ReadFeaturesAsync</c> method returns.</param>
    /// <param name="utf8Json">The stream to write to. It is left open.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">The token to cancel the writing.</param>
    /// <returns>A task that completes once the features are written.</returns>
    /// <exception cref="ArgumentException">A position is not finite. The features before it are written.</exception>
    public static Task WriteAsync(IAsyncEnumerable<GeoFeature> features, Stream utf8Json, GeoJsonSequenceWriterOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(utf8Json);
        return WriteCoreAsync(features, utf8Json, options ?? new GeoJsonSequenceWriterOptions(), cancellationToken);
    }

    private static async Task WriteCoreAsync(IAsyncEnumerable<GeoFeature> features, Stream utf8Json, GeoJsonSequenceWriterOptions options, CancellationToken cancellationToken)
    {
        var geoJsonOptions = CreateGeoJsonOptions(options);
        var buffer = new ArrayBufferWriter<byte>();
        var writer = GeoJson.CreateWriter(buffer);
        await using (writer.ConfigureAwait(false))
        {
            await foreach (var feature in features.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (feature.Geometry is not null)
                {
                    GeoValidation.EnsureFinite(feature.Geometry, nameof(features));
                }

                WriteRecord(feature, buffer, writer, options, geoJsonOptions);
                await utf8Json.WriteAsync(buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static GeoJsonWriterOptions CreateGeoJsonOptions(GeoJsonSequenceWriterOptions options) => new() { WriteBoundingBoxes = options.WriteBoundingBoxes, FollowRightHandRule = options.FollowRightHandRule };

    private static void WriteRecord(GeoFeature feature, ArrayBufferWriter<byte> buffer, Utf8JsonWriter writer, GeoJsonSequenceWriterOptions options, GeoJsonWriterOptions geoJsonOptions)
    {
        buffer.ResetWrittenCount();
        writer.Reset();
        if (!options.NewlineDelimited)
        {
            buffer.Write([GeoJsonSequenceReader.RecordSeparator]);
        }

        GeoJson.WriteFeature(writer, feature, geoJsonOptions);
        writer.Flush();
        buffer.Write("\n"u8);
    }
}
