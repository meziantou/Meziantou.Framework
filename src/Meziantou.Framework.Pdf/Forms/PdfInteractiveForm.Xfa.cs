using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfInteractiveForm
{
    /// <summary>
    /// Gets the XFA form of the interactive form (<c>/XFA</c>, ISO 32000-2, 12.7.9): its packets and the values of its
    /// data, or <see langword="null"/> when the form has none.
    /// </summary>
    public PdfXfaForm? Xfa => Dictionary is { } dictionary && dictionary.GetResolved(PdfXfaForm.XfaName) is PdfStream or PdfArray ? new PdfXfaForm(this, dictionary) : null;

    /// <summary>
    /// Writes the values of the terminal fields to the data of the XFA form (the <c>datasets</c> packet), so that the
    /// viewers that show the XFA form of a hybrid form show the values set through the fields.
    /// </summary>
    /// <returns>The fields whose value was written, and those skipped with the reason.</returns>
    /// <remarks>
    /// <para>
    /// Each field is matched with the field of the XFA template that has its name, without the indexes of the names
    /// generated from a template (<c>form1[0].Page1[0].Name[0]</c> is <c>form1.Page1.Name</c>). Its value is written to
    /// the data node of the binding of that field: the names of its subforms (normal binding), or the path of names of a
    /// <c>dataRef</c> binding (<c>$.Customer.Name</c>, <c>$record.Name</c>). The data nodes the data does not have are created.
    /// </para>
    /// <para>
    /// The rich text fields, the list boxes with several choices, the fields without binding or with a global binding,
    /// the bindings that are not paths of names and the names of the template that are not XML names are skipped. A value
    /// removes the <c>xsi:nil</c> marker of a null data node. Only the data changes: the template, the scripts and
    /// the layout of the form are not changed.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The form has no XFA form.</exception>
    /// <exception cref="InvalidPdfContentException">The template or the <c>datasets</c> packet is not a well-formed XML document.</exception>
    public PdfXfaSynchronizationResult SynchronizeXfaData()
    {
        var xfa = Xfa ?? throw new InvalidOperationException("The form has no XFA form");
        return PdfXfaSynchronizer.Synchronize(xfa, GetFields());
    }
}
