using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The kids of a field (<c>/Kids</c>): the fields, and the widgets of the field. It is read once for all the fields that
/// refer to the same array, and used until the hierarchy of the fields changes.
/// </summary>
internal sealed class PdfFormKids(PdfArray kids, byte changeScope)
{
    private bool? _hasField;
    private List<(PdfDictionary Dictionary, PdfReference? Reference)>? _fields;
    private List<(PdfDictionary Dictionary, PdfReference? Reference)>? _widgets;

    /// <summary>Gets a value indicating whether one of the kids is a field. The kids after the first field are not read.</summary>
    public bool HasField => _hasField ??= Enumerate(isWidget: false).Any();

    /// <summary>Gets the kids that are fields.</summary>
    public IReadOnlyList<(PdfDictionary Dictionary, PdfReference? Reference)> Fields => _fields ??= Enumerate(isWidget: false).ToList();

    /// <summary>Gets the kids that are widgets of the field.</summary>
    public IReadOnlyList<(PdfDictionary Dictionary, PdfReference? Reference)> Widgets => _widgets ??= Enumerate(isWidget: true).ToList();

    private IEnumerable<(PdfDictionary Dictionary, PdfReference? Reference)> Enumerate(bool isWidget)
    {
        foreach (var item in kids)
        {
            if (PdfReference.ResolveIfReference(item) is not PdfDictionary kid)
                continue;

            // A widget becomes a field when it gets a partial name
            kid.TrackField(changeScope);
            if (PdfFormField.IsWidgetOnly(kid) == isWidget)
                yield return (kid, item as PdfReference);
        }
    }
}
