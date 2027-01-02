using System.Runtime.InteropServices;
using System.Text;
using SystemFontCollection = Meziantou.Framework.Fonts.SystemFontCollection;
using SystemFontDescriptor = Meziantou.Framework.Fonts.SystemFontDescriptor;

namespace Meziantou.Framework.WebPlatform.Css.Fonts;

/// <summary>
/// A font face installed by the host (<see cref="InstalledFontCollection"/>): a face of a font file the host added, or a face
/// of a font installed on the machine, read from its file on first use.
/// </summary>
internal sealed class InstalledFont
{
    // Not a nullable field assigned on first use: a collection can be shared by the browsing contexts of several threads,
    // and a struct is not written atomically (another thread could read a partially written value)
    private readonly Lazy<FontSelectionCapabilities> _capabilities;

    // The font of a file the host added, or the face of a font installed on the machine and its file
    private readonly OpenTypeFont? _font;
    private readonly SystemFontDescriptor? _descriptor;
    private readonly InstalledFontFile? _file;

    internal InstalledFont(OpenTypeFont font)
    {
        _font = font;
        _capabilities = new Lazy<FontSelectionCapabilities>(() => FontSelectionCapabilities.FromFont(font), LazyThreadSafetyMode.ExecutionAndPublication);
        FullName = font.FullName;
        PostScriptName = font.PostScriptName;
    }

    /// <summary>A face of a font installed on the machine: its capabilities come from the system font index, its file is read when the face is used.</summary>
    internal InstalledFont(SystemFontDescriptor descriptor, InstalledFontFile file)
    {
        _descriptor = descriptor;
        _file = file;
        _capabilities = new Lazy<FontSelectionCapabilities>(FontSelectionCapabilities.FromSystemFont(descriptor));
        FullName = descriptor.FullName ?? "";
        PostScriptName = descriptor.PostScriptName ?? "";
    }

    /// <summary>
    /// The font, or null when it is a font installed on the machine whose file cannot be loaded (it was removed or changed
    /// since the fonts of the machine were scanned, or it is locked: see <see cref="TryGetFont"/>).
    /// </summary>
    public OpenTypeFont? Font => TryGetFont(out var font) ? font : null;

    /// <summary>
    /// Gets the font, or null when its file is not a valid font file, and whether the answer can be kept: it can change when
    /// the file cannot be read now.
    /// </summary>
    /// <returns>false when the file cannot be read, for example because another process locks it: the next call reads it again.</returns>
    public bool TryGetFont(out OpenTypeFont? font)
    {
        if (_descriptor is null || _file is null)
        {
            font = _font;
            return true;
        }

        var isRead = _file.TryGetFile(out var file);
        font = file is not null && _descriptor.FaceIndex < file.Faces.Count ? file.Faces[_descriptor.FaceIndex] : null;
        return isRead;
    }

    /// <summary>The full name of the font (used by <c>local()</c>).</summary>
    public string FullName { get; }

    /// <summary>The PostScript name of the font (used by <c>local()</c>).</summary>
    public string PostScriptName { get; }

    /// <summary>The styles of the font (its weight, width and style, or the ranges of its variation axes), for the font matching.</summary>
    public FontSelectionCapabilities Capabilities => _capabilities.Value;

    /// <summary>
    /// Whether the font has a glyph for a character: a font installed on the machine answers from the character map of the
    /// system font index, without loading its file.
    /// </summary>
    /// <returns>false when the character map cannot be read now: the answer can change (see <see cref="SystemFontDescriptor.TryCovers"/>).</returns>
    public bool TryCovers(int codePoint, out bool isCovered)
    {
        if (_descriptor is null)
        {
            isCovered = _font?.HasGlyph(codePoint) == true;
            return true;
        }

        if (Rune.IsValid(codePoint))
            return _descriptor.TryCovers(new Rune(codePoint), out isCovered);

        isCovered = false;
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => FullName;
}

/// <summary>
/// A font file of the machine, shared by its faces and read when one of them is used. The file is read once, whether or not
/// it is a valid font file, but a file that cannot be read (it is locked, or it was moved) may be readable later: this is not
/// remembered, and the file is read again when it is next needed.
/// </summary>
internal sealed class InstalledFontFile(string path)
{
    private readonly Lock _lock = new();
    private FontFile? _file;
    private volatile bool _isRead;

    /// <summary>Gets the file, or null when it is not a valid font file or is larger than the limit of the font reader.</summary>
    /// <returns>false when the file cannot be read now.</returns>
    public bool TryGetFile(out FontFile? file)
    {
        if (!_isRead)
        {
            lock (_lock)
            {
                if (!_isRead)
                {
                    if (!TryRead(path, out file))
                        return false;

                    _file = file;
                    _isRead = true;
                }
            }
        }

        file = _file;
        return true;
    }

    private static bool TryRead(string path, out FontFile? file)
    {
        file = null;
        try
        {
            // A file larger than the limit of the font reader is not read to be rejected
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);
            if (stream.Length <= FontFile.MaxInstalledFontLength)
            {
                file = FontFile.LoadInstalled(stream);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or global::System.Security.SecurityException)
        {
            return false;
        }
    }
}

/// <summary>
/// The fonts that a host installs in addition to the bundled fonts (<see cref="BundledFonts"/>), for the documents of a
/// browsing context (<see cref="Dom.BrowsingContextOptions.InstalledFonts"/>):
/// <list type="bullet">
/// <item>the installed families (<see cref="Add"/>), which a <c>font-family</c> and a <c>local()</c> source can name
/// (https://drafts.csswg.org/css-fonts-4/#font-family-prop): a bundled family hides an installed family of the same
/// name;</item>
/// <item>the fonts of the installed font fallback (<see cref="AddFallback"/>, https://drafts.csswg.org/css-fonts-4/#installed-font-fallback),
/// searched after the bundled fonts for the characters of their ranges that no other font supports. They cannot be named.</item>
/// </list>
/// The bundled fonts are always searched first: the collection changes neither the default font nor the fonts of the
/// characters that the bundled fonts support. <see cref="System"/> is the collection of the fonts installed on the machine
/// (<see cref="Dom.BrowsingContextOptions.UseSystemFonts"/>).
/// </summary>
/// <remarks>
/// The collection is filled before it is given to a browsing context: it must not change afterwards (the font matching
/// caches its results). The fonts are immutable: a collection can be shared by the browsing contexts of several threads.
/// </remarks>
internal sealed class InstalledFontCollection
{
    // A result that a file that could not be read may change is kept for a second only: long enough for a text not to read the
    // file again for each of its characters
    private const long DefaultRetryDelay = 1000;

    private static readonly Lazy<InstalledFontCollection> SystemCollection = new(() => FromSystemFonts(SystemFontCollection.Default), LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly Dictionary<string, List<InstalledFont>> _families = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InstalledFont> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<InstalledFont> _fonts = [];
    private readonly List<FallbackFont> _fallbacks = [];

    /// <summary>The families of the installed fonts, in the order of the fonts, for the system font fallback (see <see cref="FindSystemFallbackFamily"/>).</summary>
    private readonly List<(string Family, InstalledFont Font)> _fallbackCandidates = [];

    /// <summary>The system font fallback of each character searched.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, SystemFallback> _systemFallbackFamilies = new();

    /// <summary>
    /// The families searched first by the system font fallback (see <see cref="FindSystemFallbackFamily"/>), the ones the
    /// browsers use on macOS, Windows and Linux for the emoji and the scripts that the bundled fonts do not have. The other
    /// installed fonts are searched after them.
    /// </summary>
    private static readonly string[] PreferredFallbackFamilies =
    [
        "Apple Color Emoji", "Segoe UI Emoji", "Noto Color Emoji",
        "PingFang SC", "Hiragino Sans", "Apple SD Gothic Neo", "Microsoft YaHei", "Yu Gothic", "Malgun Gothic", "Noto Sans CJK SC",
        "Geeza Pro", "Kohinoor Devanagari", "Thonburi", "Arial Hebrew", "Segoe UI", "Nirmala UI", "Leelawadee UI",
        "Noto Sans", "Noto Sans Arabic", "Noto Sans Devanagari", "Noto Sans Thai", "Noto Sans Hebrew", "DejaVu Sans",
        "Arial Unicode MS", "Apple Symbols", "Segoe UI Symbol",
    ];

    /// <summary>A font of the installed font fallback: it is only used for the characters of its ranges.</summary>
    internal readonly record struct FallbackFont(InstalledFont Font, UnicodeRangeSet Ranges);

    /// <summary>The result of the system font fallback for a character.</summary>
    /// <param name="Family">The family, or null when no installed font has the character.</param>
    /// <param name="RetryTime">When the character is searched again (<see cref="Environment.TickCount64"/>), or null when the result is final.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SystemFallback(string? Family, long? RetryTime);

    /// <summary>
    /// The fonts installed on the machine (<see cref="SystemFontCollection.Default"/>), scanned when the property is first
    /// read: their families can be named, and their files are read when a face is used. They have no installed font fallback.
    /// </summary>
    public static InstalledFontCollection System => SystemCollection.Value;

    /// <summary>How long a system font fallback that depends on a file that could not be read is kept, in milliseconds.</summary>
    internal long RetryDelay { get; set; } = DefaultRetryDelay;

    /// <summary>The fonts of the installed families, in the order they were added.</summary>
    public IReadOnlyList<InstalledFont> Fonts => _fonts;

    /// <summary>The fonts of the installed font fallback, in the order they are searched.</summary>
    public IReadOnlyList<FallbackFont> Fallbacks => _fallbacks;

    /// <summary>
    /// Whether the installed font fallback searches all the fonts of the collection for the characters that no other font
    /// has (see <see cref="FindSystemFallbackFamily"/>): the collection of the fonts of the machine.
    /// </summary>
    public bool HasSystemFallback { get; private set; }

    /// <summary>
    /// Returns the family of the system font fallback for a character (https://drafts.csswg.org/css-fonts-4/#installed-font-fallback),
    /// or null: the first of <see cref="PreferredFallbackFamilies"/> that has a glyph for it, else the family of the first
    /// installed font that has one (the last resort font of macOS, whose glyphs are pictures of missing characters, and the
    /// fonts that cannot be loaded are skipped). The result of each character is cached: the collection is shared by the
    /// documents. A result found while the file of a font searched before could not be read (it is locked) is only kept for
    /// <see cref="RetryDelay"/>.
    /// </summary>
    public string? FindSystemFallbackFamily(int codePoint)
    {
        if (_systemFallbackFamilies.TryGetValue(codePoint, out var cached) && (cached.RetryTime is not { } retryTime || Environment.TickCount64 < retryTime))
            return cached.Family;

        var hasUnreadableFile = false;
        var family = FindSystemFallbackFamilyCore(codePoint, ref hasUnreadableFile);
        var result = new SystemFallback(family, hasUnreadableFile ? Environment.TickCount64 + RetryDelay : null);

        // The final result that another thread found in the meantime is kept
        return _systemFallbackFamilies.AddOrUpdate(codePoint, static (_, result) => result, static (_, existing, result) => existing.RetryTime is null ? existing : result, result).Family;
    }

    /// <param name="codePoint">The character.</param>
    /// <param name="hasUnreadableFile">Set when a font was passed over because its file cannot be read now: the result can change.</param>
    private string? FindSystemFallbackFamilyCore(int codePoint, ref bool hasUnreadableFile)
    {
        foreach (var family in PreferredFallbackFamilies)
        {
            if (!_families.TryGetValue(family, out var fonts))
                continue;

            foreach (var font in fonts)
            {
                if (IsUsable(font, codePoint, ref hasUnreadableFile))
                    return family;
            }
        }

        foreach (var (family, font) in _fallbackCandidates)
        {
            if (IsUsable(font, codePoint, ref hasUnreadableFile))
                return family;
        }

        return null;

        // (a font whose file cannot be loaded, e.g. larger than the limit of the font reader, is skipped)
        static bool IsUsable(InstalledFont font, int codePoint, ref bool hasUnreadableFile)
        {
            OpenTypeFont? loaded = null;
            if (!font.TryCovers(codePoint, out var isCovered) || (isCovered && !font.TryGetFont(out loaded)))
            {
                hasUnreadableFile = true;
                return false;
            }

            return loaded is not null;
        }
    }

    /// <summary>
    /// Installs the faces of a font file (OpenType, TrueType, a collection, WOFF or WOFF2). A face belongs to the families of
    /// all its family names (https://drafts.csswg.org/css-fonts-4/#localized-name-matching: the localized names match too).
    /// </summary>
    /// <returns>false when the data is not a valid font file.</returns>
    public bool Add(ReadOnlySpan<byte> data)
    {
        if (FontFile.Load(data) is not { } file)
            return false;

        foreach (var face in file.Faces)
        {
            AddFont(new InstalledFont(face), face.GetFamilyNames());
        }

        return true;
    }

    /// <summary>
    /// Creates the collection of fonts installed on the machine, or in directories (<see cref="SystemFontCollection.Create"/>).
    /// A face belongs to the families of all its typographic family names and family names, in all the languages: the
    /// browsers find an installed face by its legacy family name too (e.g. <c>Arial Black</c>). The faces of a file share
    /// the file, read once when one of them is used.
    /// </summary>
    public static InstalledFontCollection FromSystemFonts(SystemFontCollection fonts)
    {
        var collection = new InstalledFontCollection();
        var files = new Dictionary<string, InstalledFontFile>(StringComparer.Ordinal);
        foreach (var descriptor in fonts.Fonts)
        {
            if (!files.TryGetValue(descriptor.FilePath, out var file))
            {
                file = new InstalledFontFile(descriptor.FilePath);
                files.Add(descriptor.FilePath, file);
            }

            var font = new InstalledFont(descriptor, file);
            collection.AddFont(font, descriptor.FamilyNames);
            if (!descriptor.FamilyName.TrimStart('.').Equals("LastResort", StringComparison.OrdinalIgnoreCase))
            {
                collection._fallbackCandidates.Add((descriptor.FamilyName, font));
            }
        }

        collection.HasSystemFallback = true;
        return collection;
    }

    private void AddFont(InstalledFont font, IReadOnlyList<string> familyNames)
    {
        _fonts.Add(font);
        foreach (var family in familyNames)
        {
            if (!_families.TryGetValue(family, out var fonts))
            {
                fonts = [];
                _families.Add(family, fonts);
            }

            // A face is in a family once, whatever the number of its names in that family
            if (!fonts.Contains(font))
            {
                fonts.Add(font);
            }
        }

        // The first font with a name is the one local() finds
        if (font.FullName.Length != 0)
        {
            _names.TryAdd(font.FullName, font);
        }

        if (font.PostScriptName.Length != 0)
        {
            _names.TryAdd(font.PostScriptName, font);
        }
    }

    /// <summary>Returns the installed font whose full name or PostScript name is the name (case-insensitive), or null.</summary>
    public InstalledFont? FindByName(string name) => _names.GetValueOrDefault(name);

    /// <summary>
    /// Adds the first face of a font file to the installed font fallback, for the characters of a list of ranges (the syntax
    /// of the <c>unicode-range</c> descriptor; all the characters when it is null).
    /// </summary>
    /// <returns>false when the data is not a valid font file.</returns>
    public bool AddFallback(ReadOnlySpan<byte> data, string? unicodeRange = null)
    {
        if (FontFile.Load(data) is not { Faces: [var face, ..] })
            return false;

        _fallbacks.Add(new FallbackFont(new InstalledFont(face), unicodeRange is null ? UnicodeRangeSet.All : UnicodeRangeSet.Parse(unicodeRange)));
        return true;
    }

    /// <summary>The fonts of an installed family (case-insensitive); empty when the family is not installed.</summary>
    public IReadOnlyList<InstalledFont> GetFamilyFonts(string family)
    {
        if (_families.TryGetValue(family, out var fonts))
            return fonts;

        // The names that are not ASCII are compared with the case folding of the font matching
        if (!Ascii.IsValid(family))
        {
            foreach (var (name, candidates) in _families)
            {
                if (FontSelector.FamilyNamesEqual(name, family))
                    return candidates;
            }
        }

        return [];
    }
}
