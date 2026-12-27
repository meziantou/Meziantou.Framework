using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The interactive form of a document (ISO 32000-2, 12.7): the <c>/AcroForm</c> dictionary of the catalog and its field
/// hierarchy. The fields are read from the objects each time: changes made through the object model are seen.
/// </summary>
/// <remarks>
/// Filling a field (<see cref="PdfFormField.Value"/>, <see cref="PdfCheckBoxField.IsChecked"/>,
/// <see cref="PdfChoiceField.SetSelectedValues"/>) changes its value and the appearances of its widgets only: the
/// other fields keep their values, and an incremental save keeps the signatures of the document valid.
/// <see cref="Flatten"/> draws the fields on their pages and removes them.
/// </remarks>
public sealed partial class PdfInteractiveForm
{
    private const int MaxDepth = PdfFormField.MaxDepth;
    private const int MaxFields = 100_000;

    private static readonly PdfName AcroFormName = PdfName.Create("AcroForm");
    private static readonly PdfName FieldsName = PdfName.Create("Fields");
    private static readonly PdfName NeedAppearancesName = PdfName.Create("NeedAppearances");
    private static readonly PdfName CalculationOrderName = PdfName.Create("CO");

    private readonly Dictionary<PdfArray, PdfFormKids> _kids = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfArray, IReadOnlyList<PdfChoiceOption>> _options = new(ReferenceEqualityComparer.Instance);
    private long _cacheVersion;
    private PdfFormFieldIndex? _fieldIndex;

    internal PdfInteractiveForm(PdfDocument document)
    {
        Document = document;
    }

    /// <summary>Gets the document of the form.</summary>
    public PdfDocument Document { get; }

    /// <summary>Gets the interactive form dictionary (<c>/AcroForm</c> of the catalog), or <see langword="null"/> when the document has no form.</summary>
    public PdfDictionary? Dictionary => Document.Catalog.Get<PdfDictionary>(AcroFormName);

    /// <summary>Gets a value indicating whether the document has an interactive form.</summary>
    public bool Exists => Dictionary is not null;

    /// <summary>Gets the fields at the top of the hierarchy (<c>/Fields</c>).</summary>
    public IReadOnlyList<PdfFormField> Fields
    {
        get
        {
            var result = new List<PdfFormField>();
            if (Dictionary?.Get<PdfArray>(FieldsName) is { } fields)
            {
                var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
                foreach (var item in fields)
                {
                    if (PdfReference.ResolveIfReference(item) is PdfDictionary dictionary && visited.Add(dictionary))
                    {
                        result.Add(CreateField(dictionary, item as PdfReference, parent: null));
                    }
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether viewers must generate the appearances of the fields (<c>/NeedAppearances</c>,
    /// deprecated in PDF 2.0). The library writes the appearances of the fields it fills, so it is not needed for them.
    /// </summary>
    public bool NeedAppearances
    {
        get => Dictionary?.GetBoolean(NeedAppearancesName) ?? false;
        set
        {
            if (Dictionary is { } dictionary)
            {
                dictionary[NeedAppearancesName] = value ? PdfBoolean.True : null;
            }
            else if (value)
            {
                throw new InvalidOperationException("The document has no interactive form");
            }
        }
    }

    /// <summary>
    /// Gets the fields whose values are calculated, in the order of their calculations (<c>/CO</c>, ISO 32000-2, 12.7.3):
    /// the order in which a viewer runs their calculation scripts when a value changes.
    /// </summary>
    public IReadOnlyList<PdfFormField> CalculationOrder
    {
        get
        {
            if (Dictionary?.GetResolved(CalculationOrderName) is not PdfArray order)
                return [];

            var index = GetFieldIndex();
            var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            var result = new List<PdfFormField>();
            for (var i = 0; i < order.Count; i++)
            {
                if (order.TryGetResolved<PdfDictionary>(i, out var dictionary) && visited.Add(dictionary) && index.Find(dictionary) is { } calculated)
                {
                    result.Add(calculated);
                }
            }

            return result;
        }
    }

    /// <summary>Gets the terminal fields of the form, in the order of the hierarchy: the fields that have a value and widgets.</summary>
    /// <returns>The fields.</returns>
    public IReadOnlyList<PdfFormField> GetFields()
    {
        var result = new List<PdfFormField>();
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var visitedKids = new HashSet<PdfArray>(ReferenceEqualityComparer.Instance);
        void Visit(PdfFormField field, int depth)
        {
            if (depth > MaxDepth || result.Count >= MaxFields || !visited.Add(field.Dictionary))
                return;

            if (field.IsTerminal)
            {
                result.Add(field);
                return;
            }

            if (!field.TryEnterKids(visitedKids))
                return;

            foreach (var child in field.Children)
            {
                Visit(child, depth + 1);
            }
        }

        foreach (var field in Fields)
        {
            Visit(field, depth: 0);
        }

        return result;
    }

    /// <summary>Finds a field by its fully qualified name, such as <c>address.city</c>.</summary>
    /// <param name="fullName">The fully qualified name.</param>
    /// <returns>The field, terminal or not, whose <see cref="PdfFormField.FullName"/> is the name, or <see langword="null"/>. When several fields have the name, the first one in the order of the hierarchy is returned.</returns>
    /// <remarks>The names are indexed the first time, and again after the hierarchy of the fields changes: finding many fields does not read the form for each of them.</remarks>
    public PdfFormField? FindField(string fullName)
    {
        ArgumentNullException.ThrowIfNull(fullName);
        return GetFieldIndex().Find(fullName).FirstOrDefault();
    }

    /// <summary>Gets the kids of a field, or <see langword="null"/> when it has none.</summary>
    internal PdfFormKids? GetKids(PdfDictionary field)
    {
        if (field.Get<PdfArray>(PdfNames.Kids) is not { } array)
            return null;

        ClearObsoleteCaches();
        if (!_kids.TryGetValue(array, out var kids))
        {
            array.Track(Document.Objects.ChangeScope);
            kids = new PdfFormKids(array, Document.Objects.ChangeScope);
            _kids.Add(array, kids);
        }

        return kids;
    }

    /// <summary>Gets the options of a choice field, which several fields can share.</summary>
    /// <param name="array">The array of the options (<c>/Opt</c>).</param>
    internal IReadOnlyList<PdfChoiceOption> GetOptions(PdfArray array)
    {
        ClearObsoleteCaches();
        if (_options.TryGetValue(array, out var options))
            return options;

        array.Track(Document.Objects.ChangeScope);
        options = PdfChoiceField.ReadOptions(array, Document.Objects.ChangeScope, out var isCacheable);
        if (isCacheable)
        {
            _options.Add(array, options);
        }

        return options;
    }

    /// <summary>Clears what was read from the objects that are tracked when one of them changed.</summary>
    private void ClearObsoleteCaches()
    {
        var version = Document.Objects.TrackedVersion;
        if (version != _cacheVersion)
        {
            _kids.Clear();
            _options.Clear();
            _cacheVersion = version;
        }
    }

    private PdfFormFieldIndex GetFieldIndex()
    {
        var fields = Dictionary?.Get<PdfArray>(FieldsName);
        return _fieldIndex is { } index && index.IsValid(fields) ? index : _fieldIndex = new PdfFormFieldIndex(this, fields);
    }

    /// <summary>
    /// Flattens the form: the normal appearance of each widget is drawn in the content of its page, and the fields and
    /// their widgets are removed, so that the values become content that cannot be changed. The signature fields that
    /// are signed are kept, with their widgets, so that the signatures stay.
    /// </summary>
    /// <remarks>
    /// The text fields and the choice fields whose widgets have no appearance, or all of them when
    /// <see cref="NeedAppearances"/> is set, get the appearances of their values first; when it is set, the buttons whose
    /// widgets have no appearance state (<c>/AS</c>) show the state of their values. The hidden widgets are not drawn.
    /// The fields kept keep their ancestors, without the other fields these contain. The XFA form (<see cref="Xfa"/>) is
    /// removed, and the <c>/AcroForm</c> dictionary too when no field is kept.
    /// </remarks>
    public void Flatten()
    {
        if (Dictionary is not { } dictionary)
            return;

        var needAppearances = NeedAppearances;
        var kept = new List<PdfFormField>();
        var builders = new Dictionary<PdfPage, PdfContentBuilder>();
        var widgets = new Dictionary<PdfPage, List<(PdfObject Item, PdfDictionary Dictionary)>>();
        var visitedKids = new HashSet<PdfArray>(ReferenceEqualityComparer.Instance);
        foreach (var field in GetFields())
        {
            if (field is PdfSignatureField { IsSigned: true })
            {
                kept.Add(field);
                continue;
            }

            // The widgets that several fields share are drawn once, for the first of them
            var fieldWidgets = field.GetWidgetDictionaries(includeKids: field.TryEnterKids(visitedKids));
            if (fieldWidgets.Count > 0 && field is PdfTextField or PdfChoiceField && (needAppearances || fieldWidgets.Any(widget => AppearanceDrawer.GetNormalAppearance(widget.Dictionary) is null)))
            {
                PdfFieldAppearance.Update(field, fieldWidgets);
            }

            // The viewers draw the state of the value of a button that must be drawn from its value
            var state = needAppearances && field is PdfCheckBoxField or PdfRadioButtonField ? field.GetInherited(PdfFormField.VName) as PdfName : null;
            foreach (var (widget, reference) in fieldWidgets)
            {
                if (state is not null && widget.GetName(PdfFormField.ASName) is null && PdfFieldAppearance.HasState(widget, state))
                {
                    widget[PdfFormField.ASName] = state;
                }

                if (FindPage(widget, reference) is not { } page)
                    continue;

                var flags = (PdfAnnotationFlags)unchecked((int)widget.GetInteger(PdfNames.F, 0));
                if (!flags.HasFlag(PdfAnnotationFlags.Hidden) && AppearanceDrawer.GetNormalAppearance(widget) is { } appearance)
                {
                    if (!builders.TryGetValue(page, out var builder))
                    {
                        builder = page.CreateContentBuilder();
                        builders[page] = builder;
                    }

                    AppearanceDrawer.Draw(Document, builder, widget, appearance);
                }

                if (!widgets.TryGetValue(page, out var pageWidgets))
                {
                    pageWidgets = [];
                    widgets[page] = pageWidgets;
                }

                pageWidgets.Add(((PdfObject?)reference ?? widget, widget));
            }
        }

        foreach (var builder in builders.Values)
        {
            builder.Complete();
        }

        AnnotationRemover.RemoveWidgets(Document, widgets);

        // The data of the XFA form has the values of the fields, and a viewer would show its fields rather than the pages
        PdfXfaForm.Remove(Document.Catalog, dictionary);
        if (kept.Count == 0)
        {
            Document.Catalog.Remove(AcroFormName);
            return;
        }

        // The fields kept and their ancestors: the other fields are removed from them, from the form and from the order of
        // the calculations
        var keptDictionaries = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var ancestors = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var field in kept)
        {
            keptDictionaries.Add(field.Dictionary);
            for (var ancestor = field.Parent; ancestor is not null && ancestors.Add(ancestor.Dictionary); ancestor = ancestor.Parent)
            {
                keptDictionaries.Add(ancestor.Dictionary);
            }
        }

        foreach (var ancestor in ancestors)
        {
            if (ancestor.Get<PdfArray>(PdfNames.Kids) is { } kids)
            {
                RemoveItems(kids, kid => !keptDictionaries.Contains(kid) && !PdfFormField.IsWidgetOnly(kid));
            }
        }

        if (dictionary.Get<PdfArray>(FieldsName) is { } fields)
        {
            RemoveItems(fields, field => !keptDictionaries.Contains(field));
        }

        if (dictionary.Get<PdfArray>(CalculationOrderName) is { } order)
        {
            RemoveItems(order, field => !keptDictionaries.Contains(field));
            if (order.Count == 0)
            {
                dictionary.Remove(CalculationOrderName);
            }
        }

        dictionary.Remove(NeedAppearancesName);

        static void RemoveItems(PdfArray array, Func<PdfDictionary, bool> predicate)
        {
            for (var i = array.Count - 1; i >= 0; i--)
            {
                if (array.GetResolved(i) is not PdfDictionary item || predicate(item))
                {
                    array.RemoveAt(i);
                }
            }
        }
    }

    internal PdfFormField CreateField(PdfDictionary dictionary, PdfReference? reference, PdfFormField? parent) => PdfFormField.Create(this, dictionary, reference, parent);

    /// <summary>Finds the page of a widget: its <c>/P</c> entry, or the page whose annotations have it.</summary>
    internal PdfPage? FindPage(PdfDictionary widget, PdfReference? reference)
    {
        if (widget[PdfNames.P] is PdfReference pageReference && Document.Pages.Find(pageReference) is { } page && Contains(page, widget, reference))
            return page;

        foreach (var candidate in Document.Pages)
        {
            if (Contains(candidate, widget, reference))
                return candidate;
        }

        return null;

        static bool Contains(PdfPage page, PdfDictionary widget, PdfReference? reference)
        {
            if (page.Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } annotations)
                return false;

            foreach (var item in annotations)
            {
                if ((reference is not null && reference.Equals(item)) || ReferenceEquals(PdfReference.ResolveIfReference(item), widget))
                    return true;
            }

            return false;
        }
    }

    /// <summary>Removes the fields of the widgets of a page removed from the document: a widget is removed from its field, and a field without widgets nor children from its parent.</summary>
    /// <param name="document">The document.</param>
    /// <param name="page">The page removed.</param>
    /// <param name="pages">The pages of the document: one that an invalid file has as a widget too stays in the page tree, which its <c>/Parent</c> gives.</param>
    internal static void RemovePage(PdfDocument document, PdfPage page, HashSet<PdfDictionary> pages)
    {
        if (page.Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } annotations)
            return;

        var widgets = new List<(PdfObject Item, PdfDictionary Dictionary)>();
        for (var i = 0; i < annotations.Count; i++)
        {
            if (annotations.GetResolved(i) is PdfDictionary widget && widget.GetName(PdfNames.Subtype) == PdfFormField.WidgetName && !pages.Contains(widget))
            {
                widgets.Add((annotations[i], widget));
            }
        }

        RemoveWidgets(document, widgets);
    }

    /// <summary>
    /// Removes widgets from their fields, and the fields without widgets nor children from their parents and from the order
    /// of the calculations (<c>/CO</c>), whose references would keep them in a saved file.
    /// </summary>
    /// <returns>The widgets, and the fields removed with them.</returns>
    internal static HashSet<PdfDictionary> RemoveWidgets(PdfDocument document, IEnumerable<(PdfObject Item, PdfDictionary Dictionary)> widgets)
    {
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var form = document.Catalog.Get<PdfDictionary>(AcroFormName);
        var hasStrayWidget = false;
        foreach (var (item, widget) in widgets)
        {
            removed.Add(widget);
            if (form is not null && !RemoveWidget(form, item, widget, removed))
            {
                hasStrayWidget = true;
            }
        }

        if (form is null || removed.Count == 0)
            return removed;

        // The /Parent of a widget is missing or wrong in some files: the field that has it is found from the top
        if (hasStrayWidget && form.Get<PdfArray>(FieldsName) is { } fields)
        {
            RemoveFromHierarchy(fields, removed, new HashSet<PdfArray>(ReferenceEqualityComparer.Instance), depth: 0);
        }

        if (form.Get<PdfArray>(CalculationOrderName) is { } order)
        {
            for (var i = order.Count - 1; i >= 0; i--)
            {
                if (order.GetResolved(i) is PdfDictionary field && removed.Contains(field))
                {
                    order.RemoveAt(i);
                }
            }

            if (order.Count == 0)
            {
                form.Remove(CalculationOrderName);
            }
        }

        return removed;
    }

    /// <summary>
    /// Removes the values of redacted fields from the document. Their dictionaries keep only what names them: other
    /// objects can still refer to them, such as the actions that reset or submit fields. The XFA form is removed as a
    /// whole: its data has the values of the fields again, and the binding of a field to a data node is not always known.
    /// </summary>
    internal static void RedactFields(PdfDocument document, HashSet<PdfDictionary> fields)
    {
        if (fields.Count == 0)
            return;

        if (document.Catalog.Get<PdfDictionary>(AcroFormName) is { } form)
        {
            PdfXfaForm.Remove(document.Catalog, form);
        }

        foreach (var field in fields)
        {
            foreach (var key in field.Keys.ToList())
            {
                if (key != PdfNames.Type && key != PdfNames.Subtype && key != PdfNames.Rect && key != PdfNames.Parent && key != PdfFormField.TName && key != PdfFormField.FTName && key != PdfFormField.FfName)
                {
                    field.Remove(key);
                }
            }
        }
    }

    /// <summary>Removes fields and widgets from an array of fields and from their kids, and the fields that have no kid left, which are added to the removed ones.</summary>
    private static void RemoveFromHierarchy(PdfArray container, HashSet<PdfDictionary> removed, HashSet<PdfArray> visited, int depth)
    {
        for (var i = container.Count - 1; i >= 0; i--)
        {
            if (container.GetResolved(i) is not PdfDictionary field)
                continue;

            if (!removed.Contains(field))
            {
                if (depth >= MaxDepth || field.Get<PdfArray>(PdfNames.Kids) is not { Count: > 0 } kids || !visited.Add(kids))
                    continue;

                RemoveFromHierarchy(kids, removed, visited, depth + 1);
                if (kids.Count > 0)
                    continue;

                removed.Add(field);
            }

            container.RemoveAt(i);
        }
    }

    /// <summary>Removes a widget from the array its <c>/Parent</c> gives, and its field and ancestors that have no kid left.</summary>
    /// <returns><see langword="false"/> when one of the arrays does not have the widget or the ancestor to remove.</returns>
    private static bool RemoveWidget(PdfDictionary form, PdfObject item, PdfDictionary widget, HashSet<PdfDictionary> removed)
    {
        var node = widget;
        var isFound = false;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            var parent = node.Get<PdfDictionary>(PdfNames.Parent);
            var container = parent?.Get<PdfArray>(PdfNames.Kids) ?? form.Get<PdfArray>(FieldsName);
            if (container is null)
                break;

            isFound = Remove(container, item, node) && (isFound || depth == 0);
            removed.Add(node);

            // Only a field whose last kid was removed is removed in turn: a parent without /Kids is not a field that holds the
            // node (a malformed /Parent can be a page, whose removal from its own parent would remove it from the page tree)
            if (parent?.Get<PdfArray>(PdfNames.Kids) is not { Count: 0 })
                break;

            item = node[PdfNames.Parent]!;
            node = parent;
        }

        return isFound;

        static bool Remove(PdfArray array, PdfObject item, PdfDictionary dictionary)
        {
            var count = array.Count;
            for (var i = array.Count - 1; i >= 0; i--)
            {
                if (array[i].Equals(item) || ReferenceEquals(PdfReference.ResolveIfReference(array[i]), dictionary))
                {
                    array.RemoveAt(i);
                }
            }

            return array.Count < count;
        }
    }
}
