using System.Xml;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>The value of a property of an element: the text of an attribute, or an element (<c>Path.Fill</c>, or a resource).</summary>
internal sealed record XpsProperty(string? Value, XmlElement? Element);
