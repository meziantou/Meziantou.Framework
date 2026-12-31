using System.Globalization;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

internal sealed partial class DisplayListPdfWriter
{
    /// <summary>
    /// Returns the font that shows a run that has color glyphs, with their colors (its Type 3 glyphs), or null when the run
    /// is rasterized: its font cannot be embedded, its paint does not apply to the color glyphs as it does to a text, or PDF
    /// only approximates one of its glyphs.
    /// </summary>
    private PdfFont? GetColorFont(FontFace face, DrawGlyphsItem draw, int count)
    {
        // The text of a shadow is the text of the glyphs it is the shadow of: an image has none.
        // The opacity and the blend mode of a text apply to each part of a glyph, and the parts of a color glyph overlap. A
        // pattern is not the color of the parts of the glyphs that have the color of the text.
        var run = draw.Run;
        var paint = draw.Paint;
        if (draw.IsDecoration || run.Source is not null || paint is not { Style: PaintStyle.Fill, Shader: null, BlendMode: BlendMode.Normal, Color.A: >= 1 })
            return null;

        var glyphs = run.Glyphs.AsSpan(0, count);
        if (glyphs.Contains((ushort)0) || _owner.GetFont(run.Font.File, run.Font.FaceIndex, face) is not { HasColorGlyphs: true } font)
            return null;

        // Each glyph has the text of a grapheme: a run that needs a replacement text is not shown with the font, because
        // some readers lose the emojis of a replacement text
        var text = draw.AlternateText ?? run.Text;
        var graphemes = GetGraphemes(text);
        if (graphemes.Count != count || IsRightToLeft(text))
            return null;

        for (var i = 0; i < count; i++)
        {
            if (glyphs[i] >= face.GlyphCount || !_owner.IsShownWithItsColors(font, face, glyphs[i]) || !_owner.HasSameText(font, glyphs[i], graphemes[i]))
                return null;
        }

        return font;
    }

    private static List<string> GetGraphemes(string text)
    {
        var graphemes = new List<string>();
        for (var enumerator = StringInfo.GetTextElementEnumerator(text); enumerator.MoveNext();)
        {
            graphemes.Add(enumerator.GetTextElement());
        }

        return graphemes;
    }
}
