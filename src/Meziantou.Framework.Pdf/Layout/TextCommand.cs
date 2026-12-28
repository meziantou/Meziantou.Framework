using Meziantou.Framework.Pdf.Fonts;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Layout;

/// <summary>A text at a position, with its glyphs when the font shaped it to measure it, and its replacement text when a reader can misread it.</summary>
internal sealed record TextCommand(StructNode? Node, string Text, PdfFont Font, double Size, PdfColor Color, double X, double Y, ShapedText? Shaped, string? ActualText) : DrawCommand(Node)
{
    public override DrawCommand Translate(double dx, double dy) => this with { X = X + dx, Y = Y + dy };

    /// <summary>Draws the text. The current fill color must be the one of the text.</summary>
    public static void Draw(PdfContentBuilder builder, string text, PdfFont font, double size, double x, double y, ShapedText? shaped, string? actualText)
    {
        if (shaped is not null && font is EmbeddedPdfFont embedded)
        {
            builder.DrawShapedText(text, shaped, embedded, size, x, y);
        }
        else
        {
            if (actualText is not null)
            {
                builder.BeginMarkedContent("Span", new PdfDictionary { [PdfNames.ActualText] = PdfString.FromText(actualText) });
            }

            builder.DrawText(text, font, size, x, y);
            if (actualText is not null)
            {
                builder.EndMarkedContent();
            }
        }
    }
}
