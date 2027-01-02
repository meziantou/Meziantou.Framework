using System.Xml;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>The markup of a page: it finds the properties of the elements, and the resources they refer to.</summary>
internal sealed class XpsMarkup
{
    private readonly XpsResources _resources;
    private readonly Dictionary<XmlDocument, string> _partNames = [];
    private readonly Dictionary<XmlElement, Dictionary<string, XmlElement>> _dictionaries = [];

    public XpsMarkup(XmlDocument page, string partName, XpsResources resources)
    {
        _resources = resources;
        _partNames.Add(page, partName);
    }

    /// <summary>Gets the part an element is in, which its URIs are relative to.</summary>
    public string GetPartName(XmlElement element) => _partNames.GetValueOrDefault(element.OwnerDocument, "/");

    /// <summary>Gets a property: an attribute (<c>Fill="#000000"</c>), which can refer to a resource (<c>{StaticResource key}</c>), or a child element (<c>Path.Fill</c>).</summary>
    public XpsProperty? GetProperty(XmlElement element, string name)
    {
        if (XpsElement.GetAttribute(element, name) is { } value)
        {
            if (GetResourceKey(value) is not { } key)
                return new XpsProperty(value, Element: null);

            return FindResource(element, key) is { } resource ? new XpsProperty(Value: null, resource) : null;
        }

        return XpsElement.Children(element, $"{element.LocalName}.{name}").FirstOrDefault() is { } property && XpsElement.Children(property).FirstOrDefault() is { } child
            ? new XpsProperty(Value: null, child)
            : null;
    }

    /// <summary>Gets a property whose value is a matrix, or the identity.</summary>
    public PdfMatrix GetMatrix(XmlElement element, string name)
    {
        var property = GetProperty(element, name);
        var value = property?.Element is { LocalName: "MatrixTransform" } transform ? XpsElement.GetAttribute(transform, "Matrix") : property?.Value;
        return value is null ? PdfMatrix.Identity : XpsValues.ParseMatrix(value) ?? PdfMatrix.Identity;
    }

    /// <summary>Gets a property whose value is a geometry, or null when it is missing.</summary>
    public XpsGeometry? GetGeometry(XmlElement element, string name) => GetProperty(element, name) switch
    {
        { Value: { } value } => XpsGeometry.Parse(value),
        { Element: { LocalName: "PathGeometry" } geometry } => ReadPathGeometry(geometry),
        _ => null,
    };

    private XpsGeometry ReadPathGeometry(XmlElement element)
    {
        var result = new XpsGeometry();
        if (GetProperty(element, "Figures")?.Value is { } figures)
        {
            result.Figures.AddRange(XpsGeometry.Parse(figures).Figures);
        }

        result.FillRule = XpsElement.GetAttribute(element, "FillRule") is "NonZero" ? PdfFillRule.NonZero : PdfFillRule.EvenOdd;
        foreach (var figureElement in XpsElement.Children(element, "PathFigure"))
        {
            if (XpsElement.GetAttribute(figureElement, "StartPoint") is not { } start || XpsValues.ParsePoint(start) is not var (startX, startY))
                continue;

            var figure = new XpsFigure(startX, startY)
            {
                IsClosed = IsTrue(figureElement, "IsClosed", defaultValue: false),
                IsFilled = IsTrue(figureElement, "IsFilled", defaultValue: true),
            };
            foreach (var segment in XpsElement.Children(figureElement))
            {
                ReadSegment(figure, segment);
            }

            result.Figures.Add(figure);
        }

        return result.Transform(GetMatrix(element, "Transform"));
    }

    private static void ReadSegment(XpsFigure figure, XmlElement element)
    {
        var isStroked = IsTrue(element, "IsStroked", defaultValue: true);
        if (element.LocalName is "ArcSegment")
        {
            if (XpsElement.GetAttribute(element, "Point") is { } point && XpsValues.ParsePoint(point) is var (x, y) && XpsElement.GetAttribute(element, "Size") is { } size && XpsValues.ParsePoint(size) is var (radiusX, radiusY))
            {
                figure.ArcTo(radiusX, radiusY, XpsElement.GetNumber(element, "RotationAngle") ?? 0, IsTrue(element, "IsLargeArc", defaultValue: false), XpsElement.GetAttribute(element, "SweepDirection") is "Clockwise", x, y, isStroked);
            }

            return;
        }

        if (XpsElement.GetAttribute(element, "Points") is not { } value || XpsValues.ParseNumbers(value) is not { } n)
            return;

        switch (element.LocalName)
        {
            case "PolyLineSegment":
                for (var i = 0; i + 1 < n.Length; i += 2)
                {
                    figure.LineTo(n[i], n[i + 1], isStroked);
                }

                break;
            case "PolyBezierSegment":
                for (var i = 0; i + 5 < n.Length; i += 6)
                {
                    figure.CurveTo(n[i], n[i + 1], n[i + 2], n[i + 3], n[i + 4], n[i + 5], isStroked);
                }

                break;
            case "PolyQuadraticBezierSegment":
                for (var i = 0; i + 3 < n.Length; i += 4)
                {
                    figure.QuadraticTo(n[i], n[i + 1], n[i + 2], n[i + 3], isStroked);
                }

                break;
        }
    }

    private static bool IsTrue(XmlElement element, string name, bool defaultValue) => XpsElement.GetAttribute(element, name) is { } value ? value.Trim() is "true" or "1" : defaultValue;

    private static string? GetResourceKey(string value)
    {
        var trimmed = value.AsSpan().Trim();
        const string Prefix = "{StaticResource";
        return trimmed.StartsWith(Prefix, StringComparison.Ordinal) && trimmed.EndsWith("}", StringComparison.Ordinal) ? trimmed[Prefix.Length..^1].Trim().ToString() : null;
    }

    /// <summary>Finds a resource in the dictionaries of an element and of its ancestors: the closest one hides the others.</summary>
    private XmlElement? FindResource(XmlElement element, string key)
    {
        for (var node = element; node is not null; node = node.ParentNode as XmlElement)
        {
            if (!_dictionaries.TryGetValue(node, out var dictionary))
            {
                dictionary = new Dictionary<string, XmlElement>(StringComparer.Ordinal);
                if (node.LocalName is "ResourceDictionary")
                {
                    // The root of a dictionary in its own part: its resources do not refer to each other
                }
                else if (XpsElement.Children(node, node.LocalName + ".Resources").FirstOrDefault() is { } property && XpsElement.Children(property, "ResourceDictionary").FirstOrDefault() is { } dictionaryElement)
                {
                    ReadDictionary(dictionaryElement, dictionary);
                }

                _dictionaries.Add(node, dictionary);
            }

            if (dictionary.TryGetValue(key, out var resource))
                return resource;
        }

        return null;
    }

    private void ReadDictionary(XmlElement element, Dictionary<string, XmlElement> dictionary)
    {
        if (XpsElement.GetAttribute(element, "Source") is { } source)
        {
            if (XpsPackage.ResolvePartName(GetPartName(element), source) is not { } partName || _resources.GetDictionary(partName) is not { DocumentElement: { LocalName: "ResourceDictionary" } root } document)
                return;

            _partNames.TryAdd(document, partName);
            element = root;
        }

        foreach (var resource in XpsElement.Children(element))
        {
            // The attribute is x:Key, in the namespace of the keys of XPS or of OpenXPS
            foreach (XmlAttribute attribute in resource.Attributes)
            {
                if (attribute.LocalName is "Key" && attribute.NamespaceURI.Length > 0)
                {
                    dictionary.TryAdd(attribute.Value, resource);
                }
            }
        }
    }
}
