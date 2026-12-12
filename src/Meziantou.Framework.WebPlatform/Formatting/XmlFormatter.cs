using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Formatting;

/// <summary>
/// Converts a node to XML markup. <see cref="Default"/> uses the XML serialization algorithm
/// (https://w3c.github.io/DOM-Parsing/#dfn-xml-serialization); <see cref="SvgMinifyFormatter"/> produces a minified SVG
/// document.
/// </summary>
/// <remarks>
/// A formatter is immutable and can be used concurrently: each call creates the writer that holds the state of the
/// conversion. The tree is walked iteratively, so deep trees do not overflow the stack.
/// </remarks>
public abstract class XmlFormatter
{
    private protected XmlFormatter()
    {
    }

    /// <summary>
    /// The formatter that uses the XML serialization algorithm: the output is the same as <c>XMLSerializer.serializeToString()</c>
    /// (a node that cannot be serialized as well-formed XML is written as is).
    /// </summary>
    public static XmlFormatter Default { get; } = new DefaultXmlFormatter();

    /// <summary>Returns the markup of <paramref name="node"/>: an element with its descendants, the children of a document or a document fragment.</summary>
    public string Format(Node node)
    {
        using var writer = new PooledStringWriter();
        try
        {
            Format(node, writer);
            return writer.ToString();
        }
        finally
        {
            writer.Release();
        }
    }

    /// <summary>Writes the markup of <paramref name="node"/> to <paramref name="output"/>: an element with its descendants, the children of a document or a document fragment.</summary>
    public void Format(Node node, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(output);
        CreateWriter(output).Write(node);
    }

    /// <summary>Creates the writer that converts one node to markup.</summary>
    private protected abstract XmlMarkupWriter CreateWriter(TextWriter output);

    private sealed class DefaultXmlFormatter : XmlFormatter
    {
        private protected override XmlMarkupWriter CreateWriter(TextWriter output) => new(output);
    }
}
