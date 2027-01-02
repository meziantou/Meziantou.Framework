using System.Xml;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>Reads the elements of the XPS markup.</summary>
internal static class XpsElement
{
    private const string CompatibilityNamespace = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    /// <summary>
    /// Gets the child elements of the XPS markup. The elements of the other namespaces are ignored, and an
    /// <c>AlternateContent</c> element is replaced with its first choice that only needs the XPS markup, or with its fallback.
    /// </summary>
    public static IEnumerable<XmlElement> Children(XmlElement parent)
    {
        foreach (var node in parent.ChildNodes)
        {
            if (node is not XmlElement element)
                continue;

            if (XpsPackage.IsXpsNamespace(element.NamespaceURI))
            {
                yield return element;
            }
            else if (element.NamespaceURI is CompatibilityNamespace && element.LocalName is "AlternateContent" && SelectAlternative(element) is { } alternative)
            {
                foreach (var child in Children(alternative))
                    yield return child;
            }
        }
    }

    public static IEnumerable<XmlElement> Children(XmlElement parent, string localName) => Children(parent).Where(element => element.LocalName == localName);

    /// <summary>Gets the value of an attribute, or null when it is missing.</summary>
    public static string? GetAttribute(XmlElement element, string name) => element.GetAttributeNode(name)?.Value;

    public static double? GetNumber(XmlElement element, string name) => GetAttribute(element, name) is { } value ? XpsValues.ParseNumber(value) : null;

    private static XmlElement? SelectAlternative(XmlElement alternateContent)
    {
        XmlElement? fallback = null;
        foreach (var node in alternateContent.ChildNodes)
        {
            if (node is not XmlElement { NamespaceURI: CompatibilityNamespace } element)
                continue;

            if (element.LocalName is "Choice")
            {
                var prefixes = element.GetAttribute("Requires").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (prefixes.Length > 0 && Array.TrueForAll(prefixes, prefix => XpsPackage.IsXpsNamespace(element.GetNamespaceOfPrefix(prefix))))
                    return element;
            }
            else if (element.LocalName is "Fallback")
            {
                fallback ??= element;
            }
        }

        return fallback;
    }
}
