using System.Collections.ObjectModel;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Typography;

/// <summary>
/// A font face loaded from a TrueType or OpenType file (<c>.ttf</c>, <c>.otf</c>), from a WOFF or WOFF2 file, or from
/// a font collection (<c>.ttc</c>, <c>.otc</c>).
/// </summary>
/// <remarks>
/// <para>
/// A font is immutable and can be used by several threads at the same time. It keeps the bytes of its file in memory
/// for its whole lifetime, within <see cref="ImageResourceLimits.MaxFontBytes"/>, and reads its tables from them: it
/// holds no other resource and needs no disposal. The faces of a collection share the bytes.
/// </para>
/// <para>
/// A font file is untrusted input. What every use of the font needs is validated when it is loaded; the data of a
/// glyph is validated when the glyph is first needed, and the work to produce one glyph is bounded by
/// <see cref="ImageResourceLimits.MaxGlyphComplexity"/>.
/// </para>
/// </remarks>
public sealed class Font
{
    /// <summary>The greatest font size, in pixels per em.</summary>
    internal const double MaxSize = 65536;

    /// <summary>The most axes <see cref="WithVariations(ReadOnlySpan{FontVariationSetting})"/> searches for each setting; beyond, it indexes them by tag.</summary>
    private const int MaxAxesSearched = 16;

    // The font that was loaded, which its instances share the axes and the named instances of. What describes the
    // variations is created when it is first read: the faces of a collection can share a large table of variations.
    private readonly Font _source;
    private ReadOnlyCollection<FontVariationAxis>? _axes;
    private ReadOnlyCollection<FontNamedInstance>? _namedInstances;
    private ReadOnlyCollection<FontVariationSetting>? _variations;
    private ReadOnlyCollection<FontColorPalette>? _palettes;
    private WeakReference<ShapingCache?>? _shapingCache;

    internal Font(FontFace face, object? owner = null, Font? source = null)
    {
        Face = face;
        Owner = owner;
        Metrics = CreateMetrics(face);
        _source = source ?? this;
    }

    internal FontFace Face { get; }

    /// <summary>
    /// Gets what the font keeps alive: the entry of its file in the cache of the installed fonts, so that the other
    /// faces of the file are not read again while the font is in use.
    /// </summary>
    internal object? Owner { get; }

    /// <summary>
    /// Returns what shaping computed from the font for the last layout that is done with it (the digests of its lookups,
    /// the plans of its runs, the kerning of its pairs), or a new cache when another layout uses it or when the garbage
    /// collector discarded it.
    /// </summary>
    internal ShapingCache RentShapingCache()
    {
        if (Volatile.Read(ref _shapingCache) is { } reference)
        {
            lock (reference)
            {
                if (reference.TryGetTarget(out var cache) && cache is not null)
                {
                    reference.SetTarget(null);
                    return cache;
                }
            }
        }

        return new ShapingCache();
    }

    /// <summary>
    /// Returns a cache that a layout shaped the runs of the font with: it is kept for the next layout, weakly, so that a
    /// font does not keep it alive (it is rebuilt by the next layout after a full collection).
    /// </summary>
    internal void ReturnShapingCache(ShapingCache cache)
    {
        cache.Trim();
        var reference = Volatile.Read(ref _shapingCache);
        if (reference is null)
        {
            reference = new WeakReference<ShapingCache?>(target: null);
            reference = Interlocked.CompareExchange(ref _shapingCache, reference, null) ?? reference;
        }

        lock (reference)
        {
            reference.SetTarget(cache);
        }
    }

    /// <summary>Gets the name of the family of the font, such as <c>Noto Sans</c>; empty when the font has no name.</summary>
    /// <remarks>The typographic family name is used when the font has one: it groups every weight and style of the design.</remarks>
    public string FamilyName => Face.FamilyName;

    /// <summary>Gets the name of the style of the font within its family, such as <c>Bold Italic</c>; empty when the font has no name.</summary>
    public string SubfamilyName => Face.SubfamilyName;

    /// <summary>Gets the PostScript name of the font, such as <c>NotoSans-Bold</c>, or <see langword="null"/> when the font has none.</summary>
    public string? PostScriptName => Face.PostScriptName;

    /// <summary>Gets the weight of the font, from 1 to 1000: 400 is regular, 700 is bold.</summary>
    /// <remarks>For an instance of a variable font that has a weight axis (<c>wght</c>), the value of that axis, rounded.</remarks>
    public int Weight => Face.Weight;

    /// <summary>Gets a value indicating whether the font is italic or oblique.</summary>
    public bool IsItalic => Face.IsItalic;

    /// <summary>Gets a value indicating whether the font declares that all its glyphs have the same advance.</summary>
    public bool IsMonospaced => Face.IsMonospaced;

    /// <summary>Gets the number of font units per em: the scale of the coordinates of the font.</summary>
    public int UnitsPerEm => Face.UnitsPerEm;

    /// <summary>Gets the number of glyphs of the font.</summary>
    public int GlyphCount => Face.GlyphCount;

    /// <summary>Gets the vertical metrics of the font, in font units.</summary>
    /// <remarks>
    /// <para>
    /// The ascent, the descent and the line gap are the typographic values of the font when it asks for them to be
    /// used (the <c>USE_TYPO_METRICS</c> flag); else the values of its horizontal header; else its typographic values;
    /// else its Windows values.
    /// </para>
    /// <para>
    /// When the font does not declare an underline, it is 1/16 em thick with its top 1/8 em below the baseline; when it
    /// does not declare a strikethrough line, it is 1/16 em thick with its top 5/16 em above the baseline.
    /// </para>
    /// </remarks>
    public FontMetrics Metrics { get; }

    /// <summary>
    /// Gets a value indicating whether the font has glyphs that are drawn with their own colors, such as emoji: layers
    /// of colors or graphs of paints (the <c>COLR</c> table).
    /// </summary>
    /// <remarks>
    /// <see cref="DrawingCanvas.FillText(Brush, TextLayout, PointD)"/> draws these glyphs with their colors; the brush of
    /// the text is the color of the parts of a glyph the font leaves to it. Stroking a text, and its path, use the
    /// outlines of the glyphs.
    /// </remarks>
    public bool HasColorGlyphs => Face.HasColorGlyphs;

    /// <summary>Gets the palettes of a color font (the <c>CPAL</c> table). Empty for a font without palette.</summary>
    public IReadOnlyList<FontColorPalette> ColorPalettes => _palettes ??= Array.AsReadOnly(CreatePalettes(Face));

    /// <summary>Gets the axes of a variable font: what can vary, and in what range. Empty for a font that does not vary.</summary>
    public IReadOnlyList<FontVariationAxis> VariationAxes => GetOrCreate(ref _source._axes, CreateAxes);

    /// <summary>Gets the instances a variable font names, such as "Light" or "Bold Condensed". Empty for a font that names none.</summary>
    public IReadOnlyList<FontNamedInstance> NamedInstances => GetOrCreate(ref _source._namedInstances, CreateNamedInstances);

    /// <summary>
    /// Gets the value of each axis of a variable font for this font, in the order of <see cref="VariationAxes"/>: the
    /// defaults for a font as it is loaded, the values of the instance for a font <see cref="WithVariations(ReadOnlySpan{FontVariationSetting})"/>
    /// returned. Empty for a font that does not vary.
    /// </summary>
    public IReadOnlyList<FontVariationSetting> Variations => GetOrCreate(ref _variations, CreateVariations);

    /// <summary>Gets an instance of a variable font: the same font with other values of its axes.</summary>
    /// <param name="settings">
    /// The values of the axes. An axis that is not named has its default value, whatever its value in this font; a value
    /// outside the range of its axis is brought to the nearest end of the range; a tag that is not one of the axes of
    /// the font is ignored; when an axis is named several times, its last value is used.
    /// </param>
    /// <returns>
    /// A font that shares the data of this one: its outlines, its advances, its metrics and the positions of its
    /// layout tables are the ones of the instance. For a font that does not vary, the font itself.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Creating an instance reads no glyph: it normalizes the values (with the <c>avar</c> table of the font) and
    /// computes how much of each region of the variation data applies. The glyphs are varied when they are needed:
    /// their points are not rounded, so an instance is as smooth as the default one. The advances and the metrics of
    /// an instance are whole font units.
    /// </para>
    /// <para>The instances of a font are different fonts for text layout: a text that uses two of them is shaped in two runs.</para>
    /// </remarks>
    public Font WithVariations(params ReadOnlySpan<FontVariationSetting> settings)
    {
        var axes = Face.Axes;
        if (axes.IsEmpty)
            return this;

        Span<int> coordinates = axes.Length <= 64 ? stackalloc int[axes.Length] : new int[axes.Length];
        for (var i = 0; i < coordinates.Length; i++)
        {
            coordinates[i] = axes[i].Default;
        }

        // The axes of each tag, found in a table when there are many: a font can have thousands of axes, and a named
        // instance a setting for each one. Several axes can have the same tag: each one links to the next.
        Dictionary<uint, int>? firstAxes = null;
        int[]? nextAxes = null;
        if (coordinates.Length > MaxAxesSearched && settings.Length > 1)
        {
            firstAxes = new Dictionary<uint, int>(coordinates.Length);
            nextAxes = new int[coordinates.Length];
            for (var i = coordinates.Length - 1; i >= 0; i--)
            {
                nextAxes[i] = firstAxes.TryGetValue(axes[i].Tag, out var next) ? next : -1;
                firstAxes[axes[i].Tag] = i;
            }
        }

        foreach (var setting in settings)
        {
            var tag = setting.TagValue;

            // A 16.16 fixed-point number; the face brings it into the range of the axis.
            var value = (int)Math.Clamp(Math.Round(setting.Value * 65536, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
            if (firstAxes is not null)
            {
                for (var i = firstAxes.GetValueOrDefault(tag, -1); i >= 0; i = nextAxes![i])
                {
                    coordinates[i] = value;
                }

                continue;
            }

            for (var i = 0; i < coordinates.Length; i++)
            {
                if (axes[i].Tag == tag)
                {
                    coordinates[i] = value;
                }
            }
        }

        FontFace instance;
        try
        {
            instance = Face.WithCoordinates(coordinates);
        }
        catch (FontException exception)
        {
            throw FontExceptionTranslation.Translate(exception);
        }

        return new Font(instance, Owner, _source);
    }

    /// <summary>Gets a named instance of a variable font.</summary>
    /// <param name="instance">An instance of <see cref="NamedInstances"/>.</param>
    /// <returns>The font of the instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>.</exception>
    public Font WithVariations(FontNamedInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var settings = instance.Settings;
        var values = new FontVariationSetting[settings.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = settings[i];
        }

        return WithVariations(values);
    }

    /// <summary>Loads a font from a file. For a font collection, the first face is loaded.</summary>
    /// <param name="path">The path of the file. The file is closed before the method returns.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    /// <exception cref="UnknownImageFormatException">The file is not a font.</exception>
    /// <exception cref="InvalidImageContentException">The font is malformed or truncated.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The font uses a feature that is not supported.</exception>
    /// <exception cref="ImageResourceLimitException">A configured limit is exceeded.</exception>
    /// <exception cref="IOException">An I/O error occurred.</exception>
    public static Font Load(string path, FontLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return new Font(FontFiles.Load(path, options ?? FontLoadOptions.Default)[0]);
    }

    /// <summary>Loads a font from a stream, read from its current position to its end. For a font collection, the first face is loaded.</summary>
    /// <param name="stream">The readable source stream. It is left open and is not retained after the method returns.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable.</exception>
    /// <exception cref="UnknownImageFormatException">The data is not a font.</exception>
    /// <exception cref="InvalidImageContentException">The font is malformed or truncated.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The font uses a feature that is not supported.</exception>
    /// <exception cref="ImageResourceLimitException">A configured limit is exceeded.</exception>
    /// <exception cref="IOException">An I/O error occurred.</exception>
    public static Font Load(Stream stream, FontLoadOptions? options = null)
    {
        ValidateReadableStream(stream);
        return new Font(FontFiles.Load(stream, options ?? FontLoadOptions.Default)[0]);
    }

    /// <summary>Loads a font from the bytes of a font file. For a font collection, the first face is loaded.</summary>
    /// <param name="data">The bytes of the file. They are copied: the font does not refer to the span after the method returns.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <exception cref="UnknownImageFormatException">The data is not a font.</exception>
    /// <exception cref="InvalidImageContentException">The font is malformed or truncated.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The font uses a feature that is not supported.</exception>
    /// <exception cref="ImageResourceLimitException">A configured limit is exceeded.</exception>
    public static Font Load(ReadOnlySpan<byte> data, FontLoadOptions? options = null)
        => new(FontFiles.Load(data, options ?? FontLoadOptions.Default)[0]);

    /// <summary>Loads a PostScript Type 1 font (a PFB or a PFA file) with the metrics of its AFM file.</summary>
    /// <param name="data">The bytes of the PFB or PFA file. They are converted: the font does not refer to the span after the method returns.</param>
    /// <param name="metrics">
    /// The metrics of the font, read from its AFM file with <see cref="AfmFontMetrics.Load(ReadOnlySpan{byte}, FontResourceLimits?)"/>,
    /// or <see langword="null"/>: their kerning pairs become the kerning of the font, and their ascender, descender,
    /// cap height and x-height replace the values computed from the font program. The advance widths are always the
    /// ones of the font program.
    /// </param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <remarks>
    /// <see cref="Load(ReadOnlySpan{byte}, FontLoadOptions?)"/> reads Type 1 fonts too, without metrics. The font is
    /// converted to an OpenType font with CFF outlines when it is loaded: subroutines, flex and accented characters
    /// (<c>seac</c>) become outlines, and the hints are dropped.
    /// </remarks>
    /// <exception cref="UnknownImageFormatException">The data is not a PFB or a PFA file.</exception>
    /// <exception cref="InvalidImageContentException">The font program is malformed or truncated.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The font is a multiple master, CID-keyed or stroked font.</exception>
    /// <exception cref="ImageResourceLimitException">A configured limit is exceeded.</exception>
    public static Font LoadType1(ReadOnlySpan<byte> data, AfmFontMetrics? metrics, FontLoadOptions? options = null)
        => new(FontFiles.LoadType1(data, metrics, options ?? FontLoadOptions.Default));

    /// <summary>Loads a PostScript Type 1 font from a PFB or a PFA file, with the metrics of its AFM file.</summary>
    /// <param name="path">The path of the PFB or PFA file. The file is closed before the method returns.</param>
    /// <param name="metrics">The metrics of the font, read from its AFM file, or <see langword="null"/>; see <see cref="LoadType1(ReadOnlySpan{byte}, AfmFontMetrics?, FontLoadOptions?)"/>.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    /// <exception cref="UnknownImageFormatException">The file is not a PFB or a PFA file.</exception>
    /// <exception cref="InvalidImageContentException">The font program is malformed or truncated.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The font is a multiple master, CID-keyed or stroked font.</exception>
    /// <exception cref="ImageResourceLimitException">A configured limit is exceeded.</exception>
    /// <exception cref="IOException">An I/O error occurred.</exception>
    public static Font LoadType1(string path, AfmFontMetrics? metrics, FontLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return new Font(FontFiles.LoadType1(path, metrics, options ?? FontLoadOptions.Default));
    }

    /// <summary>Loads a face of a font installed on the machine, or of a font of the directories of a <see cref="SystemFontCollection"/>.</summary>
    /// <param name="face">The face: one of <see cref="SystemFontCollection.Fonts"/>, or what <see cref="SystemFontCollection.Match"/> or <see cref="SystemFontCollection.FindByName"/> returns.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font of the face at <see cref="SystemFontDescriptor.FaceIndex"/> of <see cref="SystemFontDescriptor.FilePath"/>, at the default instance of a variable font.</returns>
    /// <remarks>
    /// A file is read once while one of its fonts is in use: the faces of a font collection (<c>.ttc</c>) share its
    /// bytes, and a face loaded again with the same options is the same font. Once none of the fonts of a file is
    /// referenced, the file is read again the next time one of its faces is loaded.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="face"/> is <see langword="null"/>.</exception>
    /// <exception cref="UnknownImageFormatException">The file is no longer a font.</exception>
    /// <exception cref="InvalidImageContentException">The font is malformed or truncated, or the file no longer has the face.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The font uses a feature that is not supported.</exception>
    /// <exception cref="ImageResourceLimitException">A configured limit is exceeded.</exception>
    /// <exception cref="IOException">An I/O error occurred, such as a file that was removed since the fonts were scanned.</exception>
    public static Font Load(SystemFontDescriptor face, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(face);
        return InstalledFontFiles.Load(face, options ?? FontLoadOptions.Default);
    }

    /// <summary>
    /// Loads the installed font of a family that is the closest to a style: the face <see cref="SystemFontCollection.Match"/>
    /// chooses, at the instance of the style when it is a variable font.
    /// </summary>
    /// <param name="familyName">A typographic family name or a family name, in any language of the fonts, compared without case.</param>
    /// <param name="weight">The weight, from 1 to 1000: 400 is normal, 700 is bold.</param>
    /// <param name="isItalic">Whether an italic face is preferred; an oblique face, then an upright face, are used when the family has none.</param>
    /// <param name="fonts">The fonts to look in, or <see langword="null"/> for <see cref="SystemFontCollection.Default"/>, the fonts installed on the machine.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font, or <see langword="null"/> when no font has the family: another family is never used instead.</returns>
    /// <remarks>
    /// <para>
    /// When the face is a variable font, its <c>wght</c> axis is set to <paramref name="weight"/>, its <c>ital</c> axis
    /// to the italic, or, without an <c>ital</c> axis, its <c>slnt</c> axis to an oblique angle of 14 degrees for an
    /// italic; a value outside the range of its axis is brought to its nearest end. A face that is not variable is
    /// used as it is: a family without a bold face gives its closest weight, which <see cref="TextStyle.Synthesis"/>
    /// can embolden.
    /// </para>
    /// <para>The fonts of a machine differ from one machine to another: so does the font this method returns. The file is read as <see cref="Load(SystemFontDescriptor, FontLoadOptions?)"/> reads it.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="familyName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="weight"/> is not between 1 and 1000.</exception>
    /// <exception cref="UnknownImageFormatException">The file of the face is no longer a font.</exception>
    /// <exception cref="InvalidImageContentException">The font is malformed or truncated, or the file no longer has the face.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The font uses a feature that is not supported.</exception>
    /// <exception cref="ImageResourceLimitException">A configured limit is exceeded.</exception>
    /// <exception cref="IOException">An I/O error occurred, such as a file that was removed since the fonts were scanned.</exception>
    public static Font? LoadInstalled(string familyName, int weight = 400, bool isItalic = false, SystemFontCollection? fonts = null, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        ArgumentOutOfRangeException.ThrowIfLessThan(weight, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(weight, 1000);
        if ((fonts ?? SystemFontCollection.Default).Match(familyName, weight, isItalic) is not { } face)
            return null;

        return InstalledFontFiles.ApplyStyle(Load(face, options), weight, isItalic);
    }

    /// <summary>Asynchronously loads a font from a file, using asynchronous file I/O. For a font collection, the first face is loaded.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public static Task<Font> LoadAsync(string path, FontLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return LoadCoreAsync(FontFiles.LoadAsync(path, options ?? FontLoadOptions.Default, cancellationToken));
    }

    /// <summary>Asynchronously loads a font from a stream, read from its current position to its end. For a font collection, the first face is loaded.</summary>
    /// <param name="stream">The readable source stream. It is left open.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public static Task<Font> LoadAsync(Stream stream, FontLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ValidateReadableStream(stream);
        return LoadCoreAsync(FontFiles.LoadAsync(stream, options ?? FontLoadOptions.Default, cancellationToken));
    }

    /// <summary>Gets the vertical metrics of the font at a size, in pixels.</summary>
    /// <param name="size">The size of the font, in pixels per em.</param>
    /// <returns>The metrics of <see cref="Metrics"/> multiplied by <paramref name="size"/> / <see cref="UnitsPerEm"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is not a positive finite number, or is greater than 65536.</exception>
    public FontMetrics GetMetrics(double size)
    {
        ValidateSize(size, nameof(size));
        return Metrics.Scale(size / UnitsPerEm);
    }

    /// <summary>Decodes the image the font gives for the glyph of a character, in the strike that suits a size.</summary>
    /// <param name="codePoint">The character.</param>
    /// <param name="size">The size the glyph is drawn at, in pixels per em.</param>
    /// <returns>The image, or <see langword="null"/> when the font has no image for the glyph.</returns>
    /// <remarks>See <see cref="DecodeBitmapGlyph(int, double)"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is not a positive finite number, or is greater than 65536.</exception>
    /// <exception cref="InvalidImageContentException">The font or the image of the glyph is malformed.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The image uses a feature of its format that is not supported.</exception>
    /// <exception cref="ImageResourceLimitException">The image exceeds a limit of the configuration of the font.</exception>
    public BitmapGlyphImage? DecodeBitmapGlyph(Rune codePoint, double size) => DecodeBitmapGlyph(Face.MapCodePoint(codePoint.Value), size);

    /// <summary>Decodes the image the font gives for a glyph, in the strike that suits a size.</summary>
    /// <param name="glyph">The glyph, such as <see cref="PositionedGlyph.Glyph"/>.</param>
    /// <param name="size">The size the glyph is drawn at, in pixels per em.</param>
    /// <returns>The image, or <see langword="null"/> when the font has no image for the glyph or an image without pixels (a blank glyph).</returns>
    /// <remarks>
    /// <para>
    /// The strike that suits a size is the smallest one that is at least as large, else the largest one. The tables are
    /// looked at in this order: <c>sbix</c>, <c>CBDT</c>, then <c>EBDT</c> (or <c>bdat</c>), whether or not
    /// <see cref="FontLoadOptions.UseEmbeddedBitmaps"/> is set. The image is not scaled to the size.
    /// </para>
    /// <para>
    /// The encoded images (PNG, JPEG, TIFF) are decoded with the codecs of the library; the bitmaps that are not
    /// encoded, and the glyphs made of other glyphs, by the font reader. The pixels of an encoded image count toward
    /// <see cref="FontResourceLimits.MaxGlyphComplexity"/>, one operation for 16 pixels, before it is decoded.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is not a positive finite number, or is greater than 65536.</exception>
    /// <exception cref="InvalidImageContentException">The font or the image of the glyph is malformed.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The image uses a feature of its format that is not supported.</exception>
    /// <exception cref="ImageResourceLimitException">The image exceeds a limit of the configuration of the font.</exception>
    public BitmapGlyphImage? DecodeBitmapGlyph(int glyph, double size)
    {
        ValidateSize(size, nameof(size));
        try
        {
            // A bitmap without pixels, such as the one of a space, is no image.
            if (!Face.TryGetAnyBitmapGlyph(glyph, size, out var bitmap) || BitmapGlyphDecoder.IsBlank(bitmap))
                return null;

            var budget = new GlyphBudget(Face.Data.Limits);
            var image = BitmapGlyphDecoder.Decode(Face, bitmap, ref budget);
            var top = bitmap.Bottom is { } bottom ? bottom + image.Height : bitmap.Top;
            return new BitmapGlyphImage(image, bitmap.PixelsPerEmX, bitmap.PixelsPerEmY, bitmap.Left, top, bitmap.Format == BitmapGlyphFormat.Mask);
        }
        catch (FontException exception)
        {
            throw FontExceptionTranslation.Translate(exception);
        }
    }

    /// <summary>Determines whether the font has a glyph for a character.</summary>
    /// <param name="codePoint">The character.</param>
    /// <returns><see langword="true"/> when the character map of the font gives the character a glyph other than the missing glyph.</returns>
    public bool ContainsGlyph(Rune codePoint) => Face.MapCodePoint(codePoint.Value) != 0;

    internal static void ValidateSize(double size, string parameterName)
    {
        if (!(size > 0) || size > MaxSize)
            throw new ArgumentOutOfRangeException(parameterName, size, "The size of a font is a positive number of pixels per em, up to 65536.");
    }

    internal static void ValidateReadableStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("The stream is not readable.", nameof(stream));
    }

    private static async Task<Font> LoadCoreAsync(Task<FontFace[]> faces) => new((await faces.ConfigureAwait(false))[0]);

    private static FontColorPalette[] CreatePalettes(FontFace face)
    {
        if (face.PaletteCount == 0)
            return [];

        var palettes = new FontColorPalette[face.PaletteCount];
        for (var i = 0; i < palettes.Length; i++)
        {
            palettes[i] = new FontColorPalette(face, i);
        }

        return palettes;
    }

    /// <summary>Gets a list that is created when it is first read; all the readers get the same one.</summary>
    private ReadOnlyCollection<T> GetOrCreate<T>(ref ReadOnlyCollection<T>? list, Func<FontFace, T[]> create)
    {
        if (Volatile.Read(ref list) is { } existing)
            return existing;

        var created = Array.AsReadOnly(create(Face));
        return Interlocked.CompareExchange(ref list, created, null) ?? created;
    }

    /// <summary>Gets the value of each axis: the ones of the instance, or the defaults.</summary>
    private static FontVariationSetting[] CreateVariations(FontFace face)
    {
        var axes = face.Axes;
        var variations = axes.IsEmpty ? [] : new FontVariationSetting[axes.Length];
        for (var i = 0; i < variations.Length; i++)
        {
            variations[i] = new FontVariationSetting(FontTags.Format(axes[i].Tag), (face.Instance is { } instance ? instance.UserCoordinates[i] : axes[i].Default) / 65536.0);
        }

        return variations;
    }

    private static FontVariationAxis[] CreateAxes(FontFace face)
    {
        var records = face.Axes;
        if (records.IsEmpty)
            return [];

        var axes = new FontVariationAxis[records.Length];
        for (var i = 0; i < axes.Length; i++)
        {
            var tag = FontTags.Format(records[i].Tag);
            axes[i] = new FontVariationAxis(tag, face.GetName(records[i].NameId) ?? tag, records[i].Minimum / 65536.0, records[i].Default / 65536.0, records[i].Maximum / 65536.0, records[i].IsHidden);
        }

        return axes;
    }

    private static FontNamedInstance[] CreateNamedInstances(FontFace face)
    {
        var records = face.NamedInstances;
        if (records.IsEmpty)
            return [];

        var tags = new string[face.Axes.Length];
        for (var axis = 0; axis < tags.Length; axis++)
        {
            tags[axis] = FontTags.Format(face.Axes[axis].Tag);
        }

        var instances = new FontNamedInstance[records.Length];
        for (var i = 0; i < instances.Length; i++)
        {
            var record = records[i];
            var settings = new FontVariationSetting[tags.Length];
            for (var axis = 0; axis < settings.Length; axis++)
            {
                settings[axis] = new FontVariationSetting(tags[axis], record.Coordinates[axis] / 65536.0);
            }

            // The identifiers 0xFFFF and 0 say that the instance has no PostScript name.
            var postScriptName = record.PostScriptNameId is 0 or 0xFFFF ? null : face.GetName(record.PostScriptNameId);
            instances[i] = new FontNamedInstance(face.GetName(record.NameId) ?? "", postScriptName, settings);
        }

        return instances;
    }

    private static FontMetrics CreateMetrics(FontFace face)
    {
        var (ascender, descender, lineGap) = face.GetLineMetrics();

        // The defaults of the lines a font does not declare are fractions of the em.
        double unitsPerEm = face.UnitsPerEm;
        var hasUnderline = face.HasPost && face.UnderlineThickness > 0;
        var hasStrikethrough = face.HasOs2 && face.StrikeoutSize > 0;
        return new FontMetrics(
            ascent: ascender,
            descent: -descender,
            lineGap: lineGap,
            capHeight: face.CapHeight,
            xHeight: face.XHeight,
            underlinePosition: hasUnderline ? -face.UnderlinePosition : unitsPerEm / 8,
            underlineThickness: hasUnderline ? face.UnderlineThickness : unitsPerEm / 16,
            strikethroughPosition: hasStrikethrough ? face.StrikeoutPosition : unitsPerEm * 5 / 16,
            strikethroughThickness: hasStrikethrough ? face.StrikeoutSize : unitsPerEm / 16);
    }
}
