using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfInteractiveForm
{
    internal static readonly PdfName UsageRightsName = PdfName.Create("UR3");

    /// <summary>
    /// Removes a field from the form, with its descendants: it is removed from the fields of the form (<c>/Fields</c>)
    /// or from the kids of its parent, from the order of the calculations (<c>/CO</c>), and its widgets are removed from
    /// their pages. The certification of a signature field it holds is removed too, and the signature flags of the
    /// form (<c>/SigFlags</c>) are recomputed.
    /// </summary>
    /// <param name="field">The field, terminal or not.</param>
    /// <exception cref="ArgumentException">The field is not a field of this form.</exception>
    public void RemoveField(PdfFormField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!ReferenceEquals(field.Form, this))
            throw new ArgumentException("The field is not a field of this form", nameof(field));

        if (Dictionary is not { } dictionary)
            return;

        // The field and its descendants, their widgets, and the signatures they hold
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var widgets = new Dictionary<PdfPage, List<(PdfObject Item, PdfDictionary Dictionary)>>();
        var pending = new Stack<PdfFormField>();
        pending.Push(field);
        while (pending.TryPop(out var node) && removed.Count < MaxFields)
        {
            if (!removed.Add(node.Dictionary))
                continue;

            if (node is PdfSignatureField && node.Dictionary.GetResolved(PdfFormField.VName) is PdfDictionary signature)
            {
                RemoveSignatureReferences(signature);
            }

            foreach (var (widget, reference) in node.GetWidgetDictionaries())
            {
                removed.Add(widget);
                if (FindPage(widget, reference) is not { } page)
                    continue;

                if (!widgets.TryGetValue(page, out var list))
                {
                    list = [];
                    widgets[page] = list;
                }

                list.Add(((PdfObject?)reference ?? widget, widget));
            }

            if (node.Depth < MaxDepth)
            {
                foreach (var child in node.Children)
                {
                    pending.Push(child);
                }
            }
        }

        AnnotationRemover.RemoveWidgets(Document, widgets);

        // The field is in the kids of its parent, or in the fields of the form
        RemoveItems(field.Parent?.Dictionary.Get<PdfArray>(PdfNames.Kids), field.Dictionary);
        RemoveItems(field.Dictionary.Get<PdfDictionary>(PdfNames.Parent)?.Get<PdfArray>(PdfNames.Kids), field.Dictionary);
        RemoveItems(dictionary.Get<PdfArray>(FieldsName), field.Dictionary);
        if (dictionary.Get<PdfArray>(CalculationOrderName) is { } order)
        {
            for (var i = order.Count - 1; i >= 0; i--)
            {
                if (order.GetResolved(i) is PdfDictionary item && removed.Contains(item))
                {
                    order.RemoveAt(i);
                }
            }

            if (order.Count == 0)
            {
                dictionary.Remove(CalculationOrderName);
            }
        }

        UpdateSignatureFlags();

        static void RemoveItems(PdfArray? array, PdfDictionary dictionary)
        {
            if (array is null)
                return;

            for (var i = array.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(array.GetResolved(i), dictionary))
                {
                    array.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>Removes the entries of the permissions of the catalog (<c>/Perms</c>, 12.8.4.2) that refer to a signature.</summary>
    internal void RemoveSignatureReferences(PdfDictionary signature)
    {
        if (Document.Catalog.GetResolved(PdfSignatureFields.PermsName) is not PdfDictionary permissions)
            return;

        foreach (var key in permissions.Keys.ToList())
        {
            if (ReferenceEquals(permissions.GetResolved(key), signature))
            {
                permissions.Remove(key);
            }
        }

        if (permissions.Count == 0)
        {
            Document.Catalog.Remove(PdfSignatureFields.PermsName);
        }
    }

    /// <summary>
    /// Recomputes the signature flags of the form (<c>/SigFlags</c>, 12.7.3): <c>SignaturesExist</c> when it has a
    /// signature field, and <c>AppendOnly</c> when a signature field is signed; the entry is removed when it has none.
    /// </summary>
    internal void UpdateSignatureFlags()
    {
        if (Dictionary is not { } dictionary)
            return;

        var flags = 0;
        foreach (var entry in PdfSignatureFields.GetFields(Document))
        {
            if (entry.Type != "Sig")
                continue;

            flags |= 1;
            if (entry.Field.GetResolved(PdfSignatureFields.ValueName) is PdfDictionary)
            {
                flags |= 3;
                break;
            }
        }

        dictionary[PdfSignatureFields.SigFlagsName] = flags == 0 ? null : PdfInteger.Get(flags);
    }
}
