using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf.Fonts;

namespace Meziantou.Framework.Pdf.Layout;

/// <summary>
/// A part of a line of a paragraph in one style and one direction: the text of a run, or of a word of it when the line is
/// justified.
/// </summary>
/// <param name="Text">The text, in logical order.</param>
/// <param name="ShownText">The text drawn with the font: the one of a right-to-left part is in visual order when the font does not shape it.</param>
/// <param name="Font">The font.</param>
/// <param name="Size">The font size.</param>
/// <param name="Color">The color.</param>
/// <param name="Link">The URI of the link, or <see langword="null"/>.</param>
/// <param name="RunIndex">The index of the run in the paragraph.</param>
/// <param name="Width">The width of the text.</param>
/// <param name="Level">The embedding level of the text (UAX #9), or <see langword="null"/> when the whole paragraph is written from left to right.</param>
/// <param name="Shaped">The glyphs of the text, kept so that the text is not shaped again when it is drawn, or <see langword="null"/> for a standard font.</param>
/// <param name="ActualText">The replacement text of a text shown with a standard font, or <see langword="null"/>; the glyphs of a shaped text know whether they need one.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct FlowFragment(string Text, string ShownText, PdfFont Font, double Size, PdfColor Color, Uri? Link, int RunIndex, double Width, byte? Level, ShapedText? Shaped, string? ActualText)
{
    /// <summary>Measures a text of one direction.</summary>
    public static FlowFragment Create(string text, PdfFont font, double size, PdfColor color, Uri? link, int runIndex, byte? level)
    {
        bool? rightToLeft = level is { } value ? value % 2 == 1 : null;

        // A reader guesses the direction of a paragraph that has both, and can read a bracket as its mirror (UAX #9, rule
        // L4): the replacement text keeps it
        var hasMirroredCharacter = level is not null && HasMirroredCharacter(text);
        if (font is EmbeddedPdfFont embedded)
        {
            var shaped = embedded.Shape(text, rightToLeft);
            if (hasMirroredCharacter && !shaped.NeedsActualText)
            {
                shaped = shaped with { NeedsActualText = true };
            }

            return new FlowFragment(text, text, font, size, color, link, runIndex, PdfFont.ScaleWidth(embedded.GetWidth(shaped), size), level, shaped, ActualText: null);
        }

        var shownText = rightToLeft is true ? GetVisualText(text, font) : text;
        return new FlowFragment(text, shownText, font, size, color, link, runIndex, font.GetTextWidth(shownText, size), level, Shaped: null, hasMirroredCharacter ? text : null);
    }

    /// <summary>Gets another part of the line in the style of the fragment.</summary>
    public FlowFragment WithText(string text) => Create(text, Font, Size, Color, Link, RunIndex, Level);

    private static bool HasMirroredCharacter(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (UnicodeProperties.IsBidiMirrored(rune.Value))
                return true;
        }

        return false;
    }

    // A standard font shows its characters from left to right: those of a right-to-left text (the punctuation, as the font
    // has no right-to-left letter) are reversed, and mirrored (UAX #9, rules L2 and L4)
    private static string GetVisualText(string text, PdfFont font)
    {
        var characters = text.ToCharArray();
        Array.Reverse(characters);
        for (var i = 0; i < characters.Length; i++)
        {
            if (UnicodeProperties.TryGetBidiMirroringGlyph(characters[i], out var mirrored) && mirrored <= char.MaxValue && font.CanEncode([(char)mirrored]))
            {
                characters[i] = (char)mirrored;
            }
        }

        return new string(characters);
    }
}
