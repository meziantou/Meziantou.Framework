namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The labels of the labelable elements of a tree (https://html.spec.whatwg.org/multipage/forms.html#dom-lfe-labels), computed
/// for all its elements at once: the labels of each control of a tree are read in a time linear in the size of the tree.
/// The root of the tree (a document, a shadow root, or the root of a disconnected tree) keeps the index until the DOM changes.
/// </summary>
internal sealed class LabelIndex
{
    private readonly Document _document;
    private readonly int _version;

    /// <summary>The labels of each control that has a label, in tree order.</summary>
    private readonly Dictionary<HtmlElement, List<HtmlLabelElement>> _labels = new(ReferenceEqualityComparer.Instance);

    private LabelIndex(Node root)
    {
        _document = root.NodeDocument;
        _version = _document.DomVersion;
        Build(root);
    }

    /// <summary>Returns the index of the tree of a root.</summary>
    public static LabelIndex Get(Node root)
    {
        if (root.RareDataOrNull?.LabelIndex is { } index && index._version == root.NodeDocument.DomVersion && ReferenceEquals(index._document, root.NodeDocument))
            return index;

        return root.RareData.LabelIndex = new LabelIndex(root);
    }

    /// <summary>Returns the labels whose labeled control (<see cref="HtmlLabelElement.Control"/>) is an element, in tree order.</summary>
    public IReadOnlyList<HtmlLabelElement> GetLabels(HtmlElement control) => _labels.TryGetValue(control, out var labels) ? labels : [];

    private void Build(Node root)
    {
        // The labels in tree order with their labeled control, and the first element of each ID used by a for attribute
        List<(HtmlLabelElement Label, string? For, HtmlElement? Control)>? labels = null;
        Dictionary<string, Element?>? elementsById = null;

        // The indexes of the labels without for attribute that contain the current node and whose labeled control (their first
        // labelable descendant) is not found yet
        Stack<int>? openLabels = null;
        var node = root;
        while (true)
        {
            if (node is HtmlElement element)
            {
                if (element is HtmlLabelElement label)
                {
                    labels ??= [];
                    var id = label.GetAttributeValue("for");
                    if (id is null)
                    {
                        (openLabels ??= []).Push(labels.Count);
                    }
                    else
                    {
                        (elementsById ??= new(StringComparer.Ordinal)).TryAdd(id, null);
                    }

                    labels.Add((label, id, null));
                }
                else if (openLabels is { Count: > 0 } && element.IsLabelable)
                {
                    while (openLabels.TryPop(out var index))
                    {
                        labels![index] = labels[index] with { Control = element };
                    }
                }
            }

            if (node.FirstChild is { } child)
            {
                node = child;
                continue;
            }

            while (true)
            {
                if (openLabels is { Count: > 0 } && ReferenceEquals(labels![openLabels.Peek()].Label, node))
                {
                    openLabels.Pop();
                }

                if (ReferenceEquals(node, root) || node.NextSibling is not null)
                    break;

                node = node.ParentNode!;
            }

            if (ReferenceEquals(node, root))
                break;

            node = node.NextSibling!;
        }

        if (labels is null)
            return;

        if (elementsById is not null)
        {
            var missingIds = elementsById.Count;
            for (var current = root; current is not null && missingIds > 0; current = current.GetNextInTreeOrder(root))
            {
                if (current is Element { IdValue: { } id } identified && elementsById.TryGetValue(id, out var first) && first is null)
                {
                    elementsById[id] = identified;
                    missingIds--;
                }
            }
        }

        foreach (var (label, id, containedControl) in labels)
        {
            var control = id is null ? containedControl : elementsById![id] is HtmlElement { IsLabelable: true } labelable ? labelable : null;
            if (control is null)
                continue;

            if (!_labels.TryGetValue(control, out var controlLabels))
            {
                controlLabels = [];
                _labels.Add(control, controlLabels);
            }

            controlLabels.Add(label);
        }
    }
}
