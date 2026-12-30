namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The nodes that <see cref="XmlScanner"/> reports.</summary>
internal enum XmlScannerNodeType
{
    None,

    /// <summary>The start tag of an element, or an empty element, which has no <see cref="EndElement"/>.</summary>
    Element,
    EndElement,

    /// <summary>A CDATA section, or a text that is not only whitespace.</summary>
    Text,
}
