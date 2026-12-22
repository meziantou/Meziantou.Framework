
namespace Meziantou.Framework.Yaml;

/// <summary>Represents the Parser.</summary>
public static class Parser
{
    /// <summary>Creates a YAML parser with the default maximum nesting depth.</summary>
    /// <param name="reader">The YAML reader.</param>
    /// <returns>The parser.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    public static IParser CreateParser(TextReader reader)
    {
        return CreateParser(reader, maxDepth: 0);
    }

    /// <summary>Creates a YAML parser with a configurable maximum nesting depth.</summary>
    /// <param name="reader">The YAML reader.</param>
    /// <param name="maxDepth">
    /// The maximum allowed nesting depth for mappings and sequences.
    /// A value of <c>0</c> uses the default limit of 64.
    /// </param>
    /// <returns>The parser.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDepth"/> is less than 0.</exception>
    public static IParser CreateParser(TextReader reader, int maxDepth)
    {
        return CreateParser(reader, maxDepth, sourceName: null);
    }

    /// <summary>Creates a YAML parser with a configurable maximum nesting depth and optional source name.</summary>
    /// <param name="reader">The YAML reader.</param>
    /// <param name="maxDepth">
    /// The maximum allowed nesting depth for mappings and sequences.
    /// A value of <c>0</c> uses the default limit of 64.
    /// </param>
    /// <param name="sourceName">An optional source name associated with the YAML payload, such as a file path, used when reporting depth-limit failures.</param>
    /// <returns>The parser.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDepth"/> is less than 0.</exception>
    public static IParser CreateParser(TextReader reader, int maxDepth, string? sourceName)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var effectiveMaxDepth = YamlDepthHelper.GetEffectiveMaxDepth(maxDepth, nameof(maxDepth));
        return CreateParserCore(reader, new Utf8YamlReaderOptions { MaxDepth = effectiveMaxDepth }, sourceName);
    }

    /// <summary>Creates a YAML parser that reads the bytes of a stream, with the default maximum nesting depth.</summary>
    /// <param name="stream">The YAML stream: UTF-8, or UTF-16 or UTF-32 with a byte order mark.</param>
    /// <returns>The parser.</returns>
    /// <remarks>
    /// The UTF-8 bytes are read as they are, without decoding them to characters as a <see cref="StreamReader"/> would, so
    /// it is faster than <see cref="CreateParser(TextReader)"/> with a <see cref="StreamReader"/>. Invalid UTF-8 is
    /// reported as a <see cref="SyntaxErrorException"/>. The positions of the events are indexes in the text, like the
    /// ones of a <see cref="TextReader"/>, and a byte order mark is not a character of the text. The stream is not
    /// disposed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    public static IParser CreateParser(Stream stream)
    {
        return CreateParser(stream, maxDepth: 0);
    }

    /// <summary>Creates a YAML parser that reads the bytes of a stream, with a configurable maximum nesting depth.</summary>
    /// <param name="stream">The YAML stream: UTF-8, or UTF-16 or UTF-32 with a byte order mark.</param>
    /// <param name="maxDepth">
    /// The maximum allowed nesting depth for mappings and sequences.
    /// A value of <c>0</c> uses the default limit of 64.
    /// </param>
    /// <returns>The parser.</returns>
    /// <remarks>See <see cref="CreateParser(Stream)"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDepth"/> is less than 0.</exception>
    public static IParser CreateParser(Stream stream, int maxDepth)
    {
        return CreateParser(stream, maxDepth, sourceName: null);
    }

    /// <summary>Creates a YAML parser that reads the bytes of a stream, with a configurable maximum nesting depth and optional source name.</summary>
    /// <param name="stream">The YAML stream: UTF-8, or UTF-16 or UTF-32 with a byte order mark.</param>
    /// <param name="maxDepth">
    /// The maximum allowed nesting depth for mappings and sequences.
    /// A value of <c>0</c> uses the default limit of 64.
    /// </param>
    /// <param name="sourceName">An optional source name associated with the YAML payload, such as a file path, used when reporting depth-limit failures.</param>
    /// <returns>The parser.</returns>
    /// <remarks>See <see cref="CreateParser(Stream)"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDepth"/> is less than 0.</exception>
    public static IParser CreateParser(Stream stream, int maxDepth, string? sourceName)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var effectiveMaxDepth = YamlDepthHelper.GetEffectiveMaxDepth(maxDepth, nameof(maxDepth));
        return new Utf8YamlParser(stream, new Utf8YamlReaderOptions { MaxDepth = effectiveMaxDepth }, sourceName);
    }

    private static Utf8YamlParser CreateParserCore(TextReader reader, Utf8YamlReaderOptions options, string? sourceName)
    {
        if (reader is StringReader stringReader)
            return new Utf8YamlParser(stringReader.ReadToEnd(), options, sourceName);

        return new Utf8YamlParser(reader, options, sourceName);
    }
}
