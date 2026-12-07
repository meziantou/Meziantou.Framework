namespace Meziantou.Framework.Pdf.Metadata;

/// <summary>A property of a PDF/A extension schema (ISO 19005-2, 6.6.2.3.3, the <c>pdfaProperty</c> fields).</summary>
/// <param name="Name">The name of the property.</param>
/// <param name="ValueType">The type of its value, such as <c>Text</c>.</param>
/// <param name="Category">The category: <c>internal</c> or <c>external</c>.</param>
/// <param name="Description">The description of the property.</param>
internal sealed record XmpExtensionProperty(string Name, string ValueType, string Category, string Description);
