using System.Text;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.WebPlatform.Xml;

/// <summary>The XML serialization algorithm (https://w3c.github.io/DOM-Parsing/#dfn-xml-serialization), implemented by <see cref="XmlMarkupWriter"/>.</summary>
internal static class XmlSerialization
{
    /// <summary>https://w3c.github.io/DOM-Parsing/#dfn-concept-serialize-xml</summary>
    public static string Serialize(Node node, bool requireWellFormed) => Serialize(node, requireWellFormed, children: false);

    /// <summary>Serializes the children of a node (the fragment serializing algorithm for XML documents).</summary>
    public static string SerializeChildren(Node node, bool requireWellFormed) => Serialize(node, requireWellFormed, children: true);

    private static string Serialize(Node node, bool requireWellFormed, bool children)
    {
        using var output = new PooledStringWriter();
        try
        {
            var writer = new XmlMarkupWriter(output, requireWellFormed);
            if (children)
            {
                writer.WriteChildren(node);
            }
            else
            {
                writer.Write(node);
            }

            return output.ToString();
        }
        catch (XmlMarkupWriter.NotWellFormedException ex)
        {
            throw DomException.InvalidState(ex.Message);
        }
        finally
        {
            output.Release();
        }
    }

    /// <summary>
    /// Escapes an attribute value for XML markup: only the predefined XML entities and character references are
    /// emitted, and the whitespace characters are escaped so that attribute-value normalization preserves them.
    /// </summary>
    internal static void AppendEscapedAttributeValue(StringBuilder output, string value)
    {
        foreach (var c in value)
        {
            switch (c)
            {
                case '&':
                    output.Append("&amp;");
                    break;
                case '"':
                    output.Append("&quot;");
                    break;
                case '<':
                    output.Append("&lt;");
                    break;
                case '>':
                    output.Append("&gt;");
                    break;
                case '\t':
                    output.Append("&#9;");
                    break;
                case '\n':
                    output.Append("&#xA;");
                    break;
                case '\r':
                    output.Append("&#xD;");
                    break;
                default:
                    output.Append(c);
                    break;
            }
        }
    }
}
