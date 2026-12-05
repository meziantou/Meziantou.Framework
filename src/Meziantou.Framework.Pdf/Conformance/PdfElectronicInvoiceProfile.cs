namespace Meziantou.Framework.Pdf;

/// <summary>
/// A profile of a Factur-X 1.0 or ZUGFeRD 2 invoice: the set of data the XML of the invoice carries, and the value of the
/// <c>fx:ConformanceLevel</c> property of the XMP metadata.
/// </summary>
public enum PdfElectronicInvoiceProfile
{
    /// <summary>MINIMUM: the data of the header of the invoice, without lines. It is not a valid invoice in every country.</summary>
    Minimum,

    /// <summary>BASIC WL (without lines): the data of the header of the invoice and its totals, without lines.</summary>
    BasicWL,

    /// <summary>BASIC: a subset of EN 16931 with the lines of the invoice.</summary>
    Basic,

    /// <summary>EN 16931 (known as COMFORT in ZUGFeRD): the core invoice of the European standard EN 16931.</summary>
    EN16931,

    /// <summary>EXTENDED: EN 16931 with the extra data of complex invoices.</summary>
    Extended,

    /// <summary>XRECHNUNG: the German XRechnung invoice (a specification of EN 16931), in the file <c>xrechnung.xml</c>.</summary>
    XRechnung,
}
