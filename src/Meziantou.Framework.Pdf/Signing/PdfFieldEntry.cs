using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>A field of the interactive form, with its fully qualified name and its inherited type (ISO 32000-2, 12.7.4).</summary>
internal sealed record PdfFieldEntry(PdfFieldName? FieldName, PdfDictionary Field, PdfReference? Reference, string? Type, int Depth)
{
    /// <summary>Gets the fully qualified name; it is empty when neither the field nor its parents have a name.</summary>
    public string Name => FieldName?.ToString() ?? "";
}
