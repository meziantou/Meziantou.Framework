using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>
/// The TrueType fonts of Windows whose name is in Chinese, in the GBK encoding, when they are not embedded: old Chinese
/// applications write them as simple fonts, with strings whose codes are the characters in GBK, one or two bytes each.
/// The other readers recognize them by their name too.
/// </summary>
internal static class ChineseTrueTypeFont
{
    // The bytes of the names, read as Latin-1: SimSun, KaiTi, SimHei, FangSong and NSimSun
    private static readonly (string Bytes, string Name)[] Names =
    [
        ("\u00CB\u00CE\u00CC\u00E5", "SimSun"),
        ("\u00BF\u00AC\u00CC\u00E5", "KaiTi"),
        ("\u00BA\u00DA\u00CC\u00E5", "SimHei"),
        ("\u00B7\u00C2\u00CB\u00CE", "FangSong"),
        ("\u00D0\u00C2\u00CB\u00CE", "NSimSun"),
    ];

    /// <summary>Gets the English name of the family of a font, or <see langword="null"/> when it is not one of these fonts.</summary>
    public static string? TryGetFamily(PdfDictionary font)
    {
        if (font.GetName(PdfNames.Subtype) != PdfNames.TrueType || font.GetName(PdfNames.BaseFont)?.Value is not { Length: >= 4 } name)
            return null;

        foreach (var (bytes, family) in Names)
        {
            if (name.StartsWith(bytes, StringComparison.Ordinal))
                return font.Get<PdfDictionary>(PdfNames.FontDescriptor)?.GetResolved(PdfNames.FontFile2) is null ? family : null;
        }

        return null;
    }
}
