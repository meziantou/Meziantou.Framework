using System.Collections.Concurrent;
using Meziantou.Framework.Fonts;

namespace Meziantou.Framework.Pdf.Rendering.Fonts;

/// <summary>
/// Finds the font that replaces a font the document does not embed (ISO 32000-2, 9.6.2.2 and 9.8): the font the
/// resolver of the options gives; for a standard font, the bundled font of its kind; else a font
/// of the system of the same family, else a font of the system of the same kind (sans serif, serif, monospaced); else
/// the bundled font of its kind.
/// </summary>
internal static class FontSubstitution
{
    // The families of the system that look like the standard fonts, by order of preference
    private static readonly string[] SansSerif = ["Arial", "Helvetica", "Liberation Sans", "Nimbus Sans", "Arimo", "DejaVu Sans", "FreeSans", "Noto Sans", "Segoe UI"];
    private static readonly string[] Serif = ["Times New Roman", "Times", "Liberation Serif", "Nimbus Roman", "Tinos", "DejaVu Serif", "FreeSerif", "Noto Serif"];
    private static readonly string[] Monospaced = ["Courier New", "Courier", "Liberation Mono", "Nimbus Mono PS", "Cousine", "DejaVu Sans Mono", "FreeMono", "Noto Sans Mono", "Consolas"];

    // The Chinese, Japanese and Korean fonts of Windows, macOS and Linux, by order of preference
    private static readonly string[] SimplifiedChineseSerif = ["SimSun", "NSimSun", "Songti SC", "STSong", "Noto Serif CJK SC", "Source Han Serif SC", "AR PL UMing CN"];
    private static readonly string[] SimplifiedChineseSansSerif = ["SimHei", "Microsoft YaHei", "Heiti SC", "Hiragino Sans GB", "Noto Sans CJK SC", "Source Han Sans SC", "WenQuanYi Zen Hei", "PingFang SC"];
    private static readonly string[] TraditionalChineseSerif = ["MingLiU", "PMingLiU", "Songti TC", "LiSong Pro", "Noto Serif CJK TC", "Source Han Serif TC", "AR PL UMing TW"];
    private static readonly string[] TraditionalChineseSansSerif = ["Microsoft JhengHei", "Heiti TC", "Noto Sans CJK TC", "Source Han Sans TC", "PingFang TC"];
    private static readonly string[] JapaneseSerif = ["MS Mincho", "MS PMincho", "Yu Mincho", "Hiragino Mincho ProN", "Noto Serif CJK JP", "Source Han Serif", "IPAMincho", "IPAexMincho"];
    private static readonly string[] JapaneseSansSerif = ["MS Gothic", "MS PGothic", "Yu Gothic", "Meiryo", "Hiragino Sans", "Noto Sans CJK JP", "Source Han Sans", "IPAGothic", "IPAexGothic", "TakaoGothic"];
    private static readonly string[] KoreanSerif = ["Batang", "AppleMyungjo", "Noto Serif CJK KR", "Source Han Serif K", "NanumMyeongjo", "UnBatang"];
    private static readonly string[] KoreanSansSerif = ["Malgun Gothic", "Gulim", "Dotum", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Source Han Sans K", "NanumGothic", "UnDotum"];

    // The parts of the names of the serif and sans serif fonts of these scripts: many descriptors do not have the Serif flag.
    // The serif ones come first, as HeiseiMin has Hei too
    private static readonly string[] SerifNames = ["Min", "Song", "Sun", "Batang", "Myungjo", "Myeongjo", "Serif", "Kai", "FangSong"];
    private static readonly string[] SansSerifNames = ["Goth", "KakuGo", "MaruGo", "KozGo", "Hei", "Dotum", "Gulim", "Sans", "Meiryo", "Malgun"];

    private static readonly ConcurrentDictionary<(string Path, int Index), FontFace?> SystemFaces = new();

    public static FontSubstitute? Resolve(PdfFontRequest request, RenderCache cache)
    {
        if (cache.Options.FontResolver?.Invoke(request) is { } resolved)
            return new(resolved, FontSubstituteSource.Resolver);

        if (request.StandardName is not null && BundledFonts.Get(request, cache) is { } standard)
            return new(standard, FontSubstituteSource.Standard);

        return ((cache.Options.UseSystemFonts ? FindSystemFont(request, cache) : null) ?? BundledFonts.Get(request, cache)) is { } face ? new(face, FontSubstituteSource.Similar) : null;
    }

    /// <summary>
    /// Finds the font itself, not one that looks like it: the font of the resolver when it has the name of the font, else
    /// the font of the system of this name. Its glyph identifiers are then those of the document.
    /// </summary>
    public static FontFace? ResolveSameFont(PdfFontRequest request, FontSubstitute? substitute, RenderCache cache)
    {
        if (substitute is { } value && value.Source != FontSubstituteSource.Standard && IsSameFont(value.Face, request))
            return value.Face;

        if (!cache.Options.UseSystemFonts || substitute is { Source: FontSubstituteSource.Resolver } || GetCollection() is not { } collection)
            return null;

        var descriptor = collection.FindByName(request.Name) ?? Match(collection, GetFamilyName(request.Name), request);
        return descriptor is null ? null : Load(descriptor, cache);
    }

    /// <summary>Indicates whether a face is the font a document names, or another style of it.</summary>
    public static bool IsSameFont(FontFace face, PdfFontRequest request)
    {
        return string.Equals(face.PostScriptName, request.Name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(RemoveSpaces(face.FamilyName), RemoveSpaces(GetFamilyName(request.Name)), StringComparison.OrdinalIgnoreCase);
    }

    private static FontFace? FindSystemFont(PdfFontRequest request, RenderCache cache)
    {
        if (GetCollection() is not { } collection)
            return null;

        foreach (var descriptor in FindFonts(collection, request))
        {
            if (Load(descriptor, cache) is { } face)
                return face;
        }

        return null;
    }

    /// <summary>Finds the fonts of a collection that can replace a font, by order of preference: its family, the font of its name, then the families that look like it.</summary>
    internal static IEnumerable<SystemFontDescriptor> FindFonts(SystemFontCollection collection, PdfFontRequest request)
    {
        if (request.StandardName is null)
        {
            if (Match(collection, GetFamilyName(request.Name), request) is { } sameFamily)
                yield return sameFamily;

            // The name of the family can have a hyphen in the PostScript name: "MS-PGothic" is "MS PGothic"
            if (collection.FindByName(request.Name) is { } sameName)
                yield return sameName;
        }

        foreach (var family in GetFamilies(request))
        {
            if (Match(collection, family, request) is { } descriptor)
                yield return descriptor;
        }
    }

    private static SystemFontCollection? GetCollection()
    {
        try
        {
            return SystemFontCollection.Default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidFontException)
        {
            return null;
        }
    }

    private static SystemFontDescriptor? Match(SystemFontCollection collection, string family, PdfFontRequest request)
    {
        if (family.Length == 0)
            return null;

        var weight = request.IsBold ? 700 : 400;
        if (collection.Match(family, weight, request.IsItalic) is { } descriptor)
            return descriptor;

        // A PostScript name has no spaces: "ComicSansMS" is "Comic Sans MS"
        var name = collection.Fonts.FirstOrDefault(font => font.FamilyName.Contains(' ', StringComparison.Ordinal) && string.Equals(RemoveSpaces(font.FamilyName), family, StringComparison.OrdinalIgnoreCase))?.FamilyName;
        return name is null ? null : collection.Match(name, weight, request.IsItalic);
    }

    private static string RemoveSpaces(string name) => name.Replace(" ", "", StringComparison.Ordinal);

    /// <summary>Gets the family of the name of a font: <c>Garamond-BoldItalic</c> or <c>Garamond,Bold</c> is <c>Garamond</c>, and <c>TimesNewRomanPSMT</c> is <c>TimesNewRoman</c>.</summary>
    private static string GetFamilyName(string name)
    {
        var end = name.IndexOfAny(['-', ',']);
        var family = end > 0 ? name[..end] : name;
        foreach (var suffix in (ReadOnlySpan<string>)["MT", "PS"])
        {
            if (family.EndsWith(suffix, StringComparison.Ordinal))
            {
                family = family[..^2];
            }
        }

        return family;
    }

    private static IEnumerable<string> GetFamilies(PdfFontRequest request)
    {
        if (request.StandardName is null)
        {
            foreach (var name in GetFamiliesOfCollection(request))
            {
                yield return name;
            }
        }

        var kind = request.IsFixedPitch ? Monospaced : request.IsSerif ? Serif : SansSerif;
        foreach (var family in kind)
        {
            yield return family;
        }

        if (kind != SansSerif)
        {
            foreach (var family in SansSerif)
            {
                yield return family;
            }
        }
    }

    /// <summary>Gets the families that have the characters of the character collection of a font: those of its kind, then the others.</summary>
    internal static IEnumerable<string> GetFamiliesOfCollection(PdfFontRequest request)
    {
        var (serif, sansSerif) = request.CharacterCollection switch
        {
            "GB1" => (SimplifiedChineseSerif, SimplifiedChineseSansSerif),
            "CNS1" => (TraditionalChineseSerif, TraditionalChineseSansSerif),
            "Japan1" => (JapaneseSerif, JapaneseSansSerif),
            "Korea1" or "KR" => (KoreanSerif, KoreanSansSerif),
            _ => ([], []),
        };

        var isSansSerif = !HasPart(SerifNames) && HasPart(SansSerifNames);
        return isSansSerif ? sansSerif.Concat(serif) : serif.Concat(sansSerif);

        bool HasPart(string[] parts) => Array.Exists(parts, part => request.Name.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    private static FontFace? Load(SystemFontDescriptor descriptor, RenderCache cache)
    {
        return SystemFaces.GetOrAdd((descriptor.FilePath, descriptor.FaceIndex), key =>
        {
            try
            {
                var faces = FontLoader.Load(File.ReadAllBytes(key.Path), cache.FontEnvironment);
                return key.Index < faces.Length ? faces[key.Index] : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidFontException or UnsupportedFontFeatureException or FontResourceLimitException)
            {
                return null;
            }
        });
    }
}
