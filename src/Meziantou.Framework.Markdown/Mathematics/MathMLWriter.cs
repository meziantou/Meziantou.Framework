using System.Xml;

namespace Meziantou.Framework.Markdown.Mathematics;

internal static class MathMLWriter
{
    // The depth of the tree is bounded by the nesting limit of the parser
    public static void Write(MarkdownHtmlRenderer.Writer writer, MathMLNode node)
    {
        writer.AppendMarkup("<");
        writer.AppendMarkup(node.Name);
        writer.AppendMarkup(node.Attributes);
        writer.AppendMarkup(">");
        if (node.Text is not null)
        {
            WriteText(writer, node.Text);
        }

        foreach (var child in node.Children)
        {
            Write(writer, child);
        }

        writer.AppendMarkup("</");
        writer.AppendMarkup(node.Name);
        writer.AppendMarkup(">");
    }

    // The characters that XML does not allow, such as the control characters, are replaced: the MathML is well-formed
    private static void WriteText(MarkdownHtmlRenderer.Writer writer, ReadOnlySpan<char> text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (XmlConvert.IsXmlChar(text[i]))
            {
                continue;
            }

            if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]))
            {
                i++;
                continue;
            }

            writer.AppendEscaped(text[start..i]);
            writer.AppendEscaped("\uFFFD");
            start = i + 1;
        }

        writer.AppendEscaped(text[start..]);
    }
}
