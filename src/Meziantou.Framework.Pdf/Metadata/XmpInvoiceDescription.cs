namespace Meziantou.Framework.Pdf.Metadata;

/// <summary>The properties of the invoice schema of an XMP packet.</summary>
/// <param name="Standard">The specification of the schema.</param>
/// <param name="DocumentType">The type of the document (<c>DocumentType</c>).</param>
/// <param name="FileName">The name of the XML file (<c>DocumentFileName</c>).</param>
/// <param name="Version">The version of the specification (<c>Version</c>).</param>
/// <param name="ConformanceLevel">The profile (<c>ConformanceLevel</c>).</param>
internal sealed record XmpInvoiceDescription(PdfElectronicInvoiceStandard Standard, string? DocumentType, string? FileName, string? Version, string? ConformanceLevel);
