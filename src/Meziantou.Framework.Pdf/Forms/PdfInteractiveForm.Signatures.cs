using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfInteractiveForm
{
    internal static readonly PdfName UsageRightsName = PdfName.Create("UR3");

    /// <summary>
    /// Removes a field from the form, with its descendants: it is removed from the fields of the form (<c>/Fields</c>)
    /// or from the kids of its parent, from the order of the calculations (<c>/CO</c>), and its widgets are removed from
    /// their pages. The certification of a signature that no field holds anymore is removed too, and the signature flags
    /// of the form (<c>/SigFlags</c>) are recomputed.
    /// </summary>
    /// <param name="field">The field, terminal or not.</param>
    /// <exception cref="ArgumentException">The field is not a field of this form.</exception>
    public void RemoveField(PdfFormField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!ReferenceEquals(field.Form, this))
            throw new ArgumentException("The field is not a field of this form", nameof(field));

        RemoveFields([field], updateSignatureFlags: true);
    }

    /// <summary>Removes fields and their descendants; the signature flags are recomputed when asked, so that a caller that removes many fields recomputes them once.</summary>
    internal void RemoveFields(IReadOnlyCollection<PdfFormField> fields, bool updateSignatureFlags)
    {
        if (Dictionary is not { } dictionary || fields.Count == 0)
            return;

        // The fields and their descendants, their widgets, and the signatures they hold or inherit
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var signatures = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var widgets = new Dictionary<PdfPage, List<(PdfObject Item, PdfDictionary Dictionary)>>();
        var pending = new Stack<PdfFormField>();
        var visitedKids = new HashSet<PdfArray>(ReferenceEqualityComparer.Instance);
        foreach (var field in fields)
        {
            pending.Push(field);
            if (IsSignatureField(field) && field.GetInherited(PdfFormField.VName) is PdfDictionary inherited)
            {
                signatures.Add(inherited);
            }
        }

        while (pending.TryPop(out var node) && removed.Count < MaxFields)
        {
            if (!removed.Add(node.Dictionary))
                continue;

            if (node.Dictionary.GetResolved(PdfFormField.VName) is PdfDictionary signature && IsSignatureField(node))
            {
                signatures.Add(signature);
            }

            var isNewKids = node.TryEnterKids(visitedKids);
            foreach (var (widget, reference) in node.GetWidgetDictionaries(includeKids: isNewKids))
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

            if (isNewKids && node.Depth < MaxDepth)
            {
                foreach (var child in node.Children)
                {
                    pending.Push(child);
                }
            }
        }

        AnnotationRemover.RemoveWidgets(Document, widgets);

        // The fields are in the kids of their parents, or in the fields of the form
        var roots = new HashSet<PdfDictionary>(fields.Select(field => field.Dictionary), ReferenceEqualityComparer.Instance);
        var arrays = new HashSet<PdfArray>(ReferenceEqualityComparer.Instance);
        if (dictionary.Get<PdfArray>(FieldsName) is { } topFields)
        {
            arrays.Add(topFields);
        }

        foreach (var field in fields)
        {
            if (field.Parent?.Dictionary.Get<PdfArray>(PdfNames.Kids) is { } kids)
            {
                arrays.Add(kids);
            }

            if (field.Dictionary.Get<PdfDictionary>(PdfNames.Parent)?.Get<PdfArray>(PdfNames.Kids) is { } parentKids)
            {
                arrays.Add(parentKids);
            }
        }

        foreach (var array in arrays)
        {
            RemoveItems(array, roots);
        }

        if (dictionary.Get<PdfArray>(CalculationOrderName) is { } order)
        {
            RemoveItems(order, removed);
            if (order.Count == 0)
            {
                dictionary.Remove(CalculationOrderName);
            }
        }

        // The certification of a signature no field holds anymore
        if (signatures.Count > 0)
        {
            foreach (var entry in PdfSignatureFields.GetFields(Document))
            {
                if (entry.Field.GetResolved(PdfSignatureFields.ValueName) is PdfDictionary value)
                {
                    signatures.Remove(value);
                }
            }

            foreach (var signature in signatures)
            {
                RemoveSignatureReferences(signature);
            }
        }

        if (updateSignatureFlags)
        {
            UpdateSignatureFlags();
        }

        static void RemoveItems(PdfArray array, HashSet<PdfDictionary> items)
        {
            for (var i = array.Count - 1; i >= 0; i--)
            {
                if (array.GetResolved(i) is PdfDictionary item && items.Contains(item))
                {
                    array.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>Gets the fields of the hierarchy, terminal or not, by their dictionary.</summary>
    internal Dictionary<PdfDictionary, PdfFormField> GetFieldsByDictionary()
    {
        var fields = new Dictionary<PdfDictionary, PdfFormField>(ReferenceEqualityComparer.Instance);
        var visitedKids = new HashSet<PdfArray>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(PdfFormField Field, int Depth)>(Fields.Select(item => (item, 0)));
        while (pending.TryPop(out var item) && fields.Count < MaxFields)
        {
            if (!fields.TryAdd(item.Field.Dictionary, item.Field) || item.Depth >= MaxDepth || !item.Field.TryEnterKids(visitedKids))
                continue;

            foreach (var child in item.Field.Children)
            {
                pending.Push((child, item.Depth + 1));
            }
        }

        return fields;
    }

    /// <summary>Gets a value indicating whether a field, terminal or not, is a signature field (<c>/FT /Sig</c>, inherited).</summary>
    internal static bool IsSignatureField(PdfFormField field) => field is PdfSignatureField || field.GetInherited(PdfFormField.FTName) is PdfName { Value: "Sig" };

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
