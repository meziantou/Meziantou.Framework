namespace Meziantou.Framework.Pdf;

/// <summary>The specification of a hybrid electronic invoice read from a document (<see cref="PdfElectronicInvoice.Standard"/>).</summary>
public enum PdfElectronicInvoiceStandard
{
    /// <summary>Factur-X 1.0, which is also ZUGFeRD 2.1 and later: the <c>urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#</c> schema of the XMP metadata, and the file <c>factur-x.xml</c> or <c>xrechnung.xml</c>.</summary>
    FacturX,

    /// <summary>ZUGFeRD 2.0: the <c>urn:zugferd:pdfa:CrossIndustryDocument:invoice:2p0#</c> schema, and the file <c>zugferd-invoice.xml</c>.</summary>
    Zugferd20,

    /// <summary>ZUGFeRD 1.0: the <c>urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#</c> schema, and the file <c>ZUGFeRD-invoice.xml</c>. Its profiles (BASIC, COMFORT, EXTENDED) are not those of <see cref="PdfElectronicInvoiceProfile"/>.</summary>
    Zugferd10,
}
