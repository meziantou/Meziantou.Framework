namespace Meziantou.Framework.Fonts;

/// <summary>
/// Reads a font file into memory, within the limits of an environment, and creates its faces.
/// </summary>
/// <remarks>
/// <para>
/// The whole file is read: the tables of a font are a graph of offsets, and the font keeps its bytes to read them in
/// place. The bytes read are bounded by <see cref="FontResourceLimits.MaxEncodedBytes"/>, and the bytes the font keeps
/// by <see cref="FontResourceLimits.MaxFontBytes"/>, and the faces of a collection by
/// <see cref="FontResourceLimits.MaxCollectionFaces"/>.
/// </para>
/// <para>
/// A PostScript Type 1 font (a PFB or a PFA file) is converted to an OpenType font with CFF outlines when it is
/// loaded: <see cref="FontData.Bytes"/> are the bytes of that font. <see cref="LoadType1"/> adds the metrics of its AFM
/// file.
/// </para>
/// </remarks>
public static class FontLoader
{
    /// <param name="data">The bytes of the font file.</param>
    /// <param name="environment">The limits and the storage of the font code.</param>
    /// <param name="useEmbeddedBitmaps">Whether the bitmaps without colors of the font replace its outlines at the sizes they are made for.</param>
    public static FontFace[] Load(ReadOnlySpan<byte> data, FontEnvironment environment, bool useEmbeddedBitmaps = false)
    {
        var limits = environment.Limits;
        if (data.Length > limits.MaxEncodedBytes)
            throw new FontResourceLimitException(FontResourceLimitKind.EncodedBytes, limits.MaxEncodedBytes, data.Length);

        EnsureFontBytes(limits, data.Length);

        // Only the font that a container holds, or that a Type 1 font is converted to, is kept: the file is not copied.
        return TryExpand(data, environment, useEmbeddedBitmaps) ?? ParseExpanded(data.ToArray(), environment, useEmbeddedBitmaps);
    }

    /// <summary>Reads the faces of a font file from a stream.</summary>
    /// <param name="stream">The stream of the font file, read to its end.</param>
    /// <param name="environment">The limits and the storage of the font code.</param>
    /// <param name="useEmbeddedBitmaps">Whether the bitmaps without colors of the font replace its outlines at the sizes they are made for.</param>
    /// <returns>The faces of the file: one for a font, one per font of a collection.</returns>
    public static FontFace[] Load(Stream stream, FontEnvironment environment, bool useEmbeddedBitmaps = false)
        => Parse(FontStreamReader.ReadAll(stream, environment.Limits), environment, useEmbeddedBitmaps);

    /// <summary>Reads the faces of a font file from a stream, asynchronously.</summary>
    /// <param name="stream">The stream of the font file, read to its end.</param>
    /// <param name="environment">The limits and the storage of the font code.</param>
    /// <param name="useEmbeddedBitmaps">Whether the bitmaps without colors of the font replace its outlines at the sizes they are made for.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The faces of the file: one for a font, one per font of a collection.</returns>
    public static async Task<FontFace[]> LoadAsync(Stream stream, FontEnvironment environment, bool useEmbeddedBitmaps, CancellationToken cancellationToken)
    {
        var bytes = await FontStreamReader.ReadAllAsync(stream, environment.Limits, cancellationToken).ConfigureAwait(false);
        return Parse(bytes, environment, useEmbeddedBitmaps);
    }

    /// <summary>Reads a PostScript Type 1 font (a PFB or a PFA file) and the metrics of its AFM file.</summary>
    /// <param name="data">The bytes of the PFB or PFA file.</param>
    /// <param name="metrics">
    /// The metrics of the font, read from its AFM file, or <see langword="null"/>: their kerning pairs become the
    /// kerning of the font, and their ascender, descender, cap height and x-height replace the values computed from the
    /// font program. The advance widths are always the ones of the font program.
    /// </param>
    /// <param name="environment">The limits and the storage of the font code.</param>
    /// <returns>The face of the font.</returns>
    /// <exception cref="UnknownFontFormatException">The data is not a PFB or a PFA file.</exception>
    /// <exception cref="InvalidFontException">The font program is malformed.</exception>
    /// <exception cref="UnsupportedFontFeatureException">The font is a multiple master, CID-keyed or stroked font.</exception>
    /// <exception cref="FontResourceLimitException">The font exceeds a limit of the environment.</exception>
    public static FontFace LoadType1(ReadOnlySpan<byte> data, AfmFontMetrics? metrics, FontEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var limits = environment.Limits;
        if (data.Length > limits.MaxEncodedBytes)
            throw new FontResourceLimitException(FontResourceLimitKind.EncodedBytes, limits.MaxEncodedBytes, data.Length);

        if (!Type1Font.HasSignature(data))
            throw new UnknownFontFormatException("The data is not a PostScript Type 1 font: it does not start with the signature of a PFB or a PFA file.");

        return new FontFace(new FontData(Type1FontConverter.Convert(data, metrics, environment), environment), directoryOffset: 0);
    }

    private static void EnsureFontBytes(FontResourceLimits limits, long length)
    {
        if (length > limits.MaxFontBytes)
            throw new FontResourceLimitException(FontResourceLimitKind.FontBytes, limits.MaxFontBytes, length);
    }

    /// <summary>Creates the faces of a font file. The faces keep the bytes of a font; a compressed container is expanded first.</summary>
    private static FontFace[] Parse(byte[] bytes, FontEnvironment environment, bool useEmbeddedBitmaps)
        => TryExpand(bytes, environment, useEmbeddedBitmaps) ?? ParseExpanded(bytes, environment, useEmbeddedBitmaps);

    /// <summary>Creates the faces of a compressed container or of a Type 1 font, or returns <see langword="null"/> for another file.</summary>
    private static FontFace[]? TryExpand(ReadOnlySpan<byte> data, FontEnvironment environment, bool useEmbeddedBitmaps)
    {
        if (data.Length < 4)
            throw new UnknownFontFormatException("The data is not a font: it is shorter than a font signature.");

        if (Type1Font.HasSignature(data))
            return [new FontFace(new FontData(Type1FontConverter.Convert(data, metrics: null, environment), environment, useEmbeddedBitmaps), directoryOffset: 0)];

        byte[] font;
        WoffExtendedData? extendedData;
        switch (FontBinary.UInt32(data, 0))
        {
            case FontTags.Woff:
                font = WoffReader.Decode(data, environment.Limits, out extendedData);
                break;

            case FontTags.Woff2:
                font = Woff2Reader.Decode(data, environment, out extendedData);
                break;

            default:
                return null;
        }

        return ParseExpanded(font, environment, useEmbeddedBitmaps, extendedData);
    }

    /// <summary>Creates the faces of a font file that is not a compressed container, or of the font a container held.</summary>
    private static FontFace[] ParseExpanded(byte[] bytes, FontEnvironment environment, bool useEmbeddedBitmaps, WoffExtendedData? extendedData = null)
    {
        // A container holds a font, never another container.
        var limits = environment.Limits;
        EnsureFontBytes(limits, bytes.Length);
        switch (bytes.Length < 4 ? 0 : FontBinary.UInt32(bytes, 0))
        {
            case FontTags.TrueType or FontTags.AppleTrueType or FontTags.OpenTypeCff or FontTags.PostScriptType1:
                return [new FontFace(new FontData(bytes, environment, useEmbeddedBitmaps, extendedData), directoryOffset: 0)];

            case FontTags.Collection:
                return ParseCollection(new FontData(bytes, environment, useEmbeddedBitmaps, extendedData));

            case FontTags.Woff or FontTags.Woff2:
                throw FontErrors.Invalid("a WOFF file contains another WOFF file.");

            default:
                if (AfmParser.HasAfmSignature(bytes))
                    throw new UnknownFontFormatException($"The data is not a font: it is an AFM file (Adobe Font Metrics), which has metrics but no glyphs. Read it with {nameof(AfmFontMetrics)}.");

                throw new UnknownFontFormatException("The data is not a font: it does not start with the signature of a TrueType, OpenType, WOFF, WOFF2 or PostScript Type 1 font or of a font collection.");
        }
    }

    /// <summary>Reads the header of a font collection: OpenType specification, "Font Collections".</summary>
    /// <remarks>The faces that have the same table directory are one face, and the ones that have the same tables share what is read from them.</remarks>
    private static FontFace[] ParseCollection(FontData data)
    {
        var file = data.RawBytes.AsSpan();
        var majorVersion = FontBinary.UInt16(file, 4);
        if (majorVersion is not (1 or 2))
            throw FontErrors.Invalid($"the font collection has the unknown version {majorVersion}.");

        var count = FontBinary.Offset32(file, 8);
        if (count == 0)
            throw FontErrors.Invalid("the font collection has no font.");

        var maxFaces = data.Environment.Limits.MaxCollectionFaces;
        if (count > maxFaces)
            throw new FontResourceLimitException(FontResourceLimitKind.CollectionFaces, maxFaces, count);

        var offsets = FontBinary.Slice(file, 12, (long)count * 4);
        var faces = new FontFace[count];

        // Faces at the same offset are the same font: it is read once.
        var facesByOffset = new Dictionary<uint, FontFace>(count, RandomizedEqualityComparer<uint>.Instance);
        var tables = new CollectionTables(file.Length);
        for (var i = 0; i < count; i++)
        {
            var offset = FontBinary.UInt32(offsets, i * 4);
            if (!facesByOffset.TryGetValue(offset, out var face))
            {
                face = new FontFace(data, offset, tables);
                facesByOffset.Add(offset, face);
            }

            faces[i] = face;
        }

        return faces;
    }
}
