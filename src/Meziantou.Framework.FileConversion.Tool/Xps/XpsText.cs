using System.Xml;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>Reads the <c>Glyphs</c> elements.</summary>
internal sealed class XpsText(XpsResources resources)
{
    /// <summary>Reads the glyphs of an element and their positions, or returns null when there is nothing to draw.</summary>
    /// <param name="element">The element.</param>
    /// <param name="partName">The part of the element, which the URI of the font is relative to.</param>
    public XpsGlyphRun? CreateRun(XmlElement element, string partName)
    {
        if (XpsElement.GetNumber(element, "FontRenderingEmSize") is not ({ } size and > 0) || XpsElement.GetAttribute(element, "FontUri") is not { } fontUri || resources.GetFont(partName, fontUri) is not { } font)
            return null;

        // "{}" starts a text whose first character is a brace
        var text = XpsElement.GetAttribute(element, "UnicodeString") ?? "";
        if (text.StartsWith("{}", StringComparison.Ordinal))
        {
            text = text[2..];
        }

        var glyphs = XpsGlyph.Parse(text, XpsElement.GetAttribute(element, "Indices") ?? "", font.MapCodePoint);
        if (glyphs.Count is 0)
            return null;

        var simulations = XpsElement.GetAttribute(element, "StyleSimulations");
        return new XpsGlyphRun(font, glyphs, text, size)
        {
            OriginX = XpsElement.GetNumber(element, "OriginX") ?? 0,
            OriginY = XpsElement.GetNumber(element, "OriginY") ?? 0,
            IsBold = simulations is "BoldSimulation" or "BoldItalicSimulation",
            IsItalic = simulations is "ItalicSimulation" or "BoldItalicSimulation",
            IsSideways = XpsElement.GetAttribute(element, "IsSideways") is "true" or "1",

            // An odd level is a right-to-left text
            IsRightToLeft = XpsElement.GetNumber(element, "BidiLevel") is { } level && (int)level % 2 is 1,
        };
    }
}
