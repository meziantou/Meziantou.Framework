namespace Meziantou.Framework.Pdf.Metadata;

/// <summary>A PDF/A extension schema (ISO 19005-2, 6.6.2.3.3): the description of the properties of a schema that XMP 2005 does not know.</summary>
/// <param name="Name">The description of the schema (<c>pdfaSchema:schema</c>).</param>
/// <param name="NamespaceUri">The namespace of the schema (<c>pdfaSchema:namespaceURI</c>).</param>
/// <param name="Prefix">The preferred prefix of the schema (<c>pdfaSchema:prefix</c>).</param>
/// <param name="Properties">The properties of the schema.</param>
internal sealed record XmpExtensionSchema(string Name, string NamespaceUri, string Prefix, IReadOnlyList<XmpExtensionProperty> Properties);
