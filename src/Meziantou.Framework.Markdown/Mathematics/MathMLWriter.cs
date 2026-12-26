using System.Xml;

namespace Meziantou.Framework.Markdown.Mathematics;

internal static class MathMLWriter
{
    // The depth of the tree is bounded by the nesting limit of the parser
    public static void Write(PooledStringBuilder builder, MathMLNode node)
    {
        builder.Append("<");
        builder.Append(node.Name);
        builder.Append(node.Attributes);
        builder.Append(">");
        if (node.Text is not null)
        {
            WriteText(builder, node.Text);
        }

        foreach (var child in node.Children)
        {
            Write(builder, child);
        }

        builder.Append("</");
        builder.Append(node.Name);
        builder.Append(">");
    }

    // The characters that XML does not allow, such as the control characters, are replaced: the MathML is well-formed
    private static void WriteText(PooledStringBuilder builder, ReadOnlySpan<char> text)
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

            builder.AppendHtmlEscaped(text[start..i]);
            builder.AppendHtmlEscaped("\uFFFD");
            start = i + 1;
        }

        builder.AppendHtmlEscaped(text[start..]);
    }
}
