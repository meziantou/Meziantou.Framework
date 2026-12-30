using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Html;

/// <summary>
/// The nearest boundaries of the elements of a document: the elements that determine the <c>select</c> element of an
/// <c>option</c> element. The depth of the elements is not limited: the ancestors of each option inserted in deeply nested
/// elements are not visited again.
/// </summary>
internal sealed class SelectAncestorCache
{
    // Most of the options are near their boundary, or not deeply nested
    private const int MaxVisitedAncestors = 32;

    // The nearest inclusive ancestor of an element that is a boundary or, when there was none, its topmost ancestor. When an
    // element is in the dictionary, all the elements between it and its value are in it too. The insertion of a node does not
    // change the ancestors of the other nodes, except the ones of the topmost elements, whose parent is read again.
    private readonly Dictionary<Element, Element> _boundaries = new(ReferenceEqualityComparer.Instance);

    private static bool IsBoundary(Element element) =>
        element.IsHtmlNamespace && element.TagId is TagId.Select or TagId.Optgroup or TagId.Option or TagId.Datalist or TagId.Hr or TagId.Selectedcontent;

    /// <summary>
    /// Returns the nearest ancestor of an element that is a <c>select</c>, <c>optgroup</c>, <c>option</c>, <c>datalist</c>,
    /// <c>hr</c> or <c>selectedcontent</c> element, or null.
    /// </summary>
    public static Element? GetNearestBoundary(Element element)
    {
        var ancestor = element.ParentElement;
        for (var i = 0; i < MaxVisitedAncestors; i++)
        {
            if (ancestor is null)
                return null;

            if (IsBoundary(ancestor))
                return ancestor;

            ancestor = ancestor.ParentElement;
        }

        return ancestor is null ? null : ancestor.NodeDocument.GetOrCreateSelectAncestorCache().Find(ancestor);
    }

    private Element? Find(Element element)
    {
        var result = element;
        while (true)
        {
            if (_boundaries.TryGetValue(result, out var cached))
            {
                result = cached;
            }

            if (IsBoundary(result) || result.ParentElement is not { } parent)
                break;

            result = parent;
        }

        for (var current = element; ;)
        {
            ref var boundary = ref CollectionsMarshal.GetValueRefOrAddDefault(_boundaries, current, out _);
            var previous = boundary;
            if (ReferenceEquals(previous, result))
                break;

            boundary = result;
            if (ReferenceEquals(current, result))
                break;

            current = previous is null || ReferenceEquals(previous, current) ? current.ParentElement! : previous;
        }

        return IsBoundary(result) ? result : null;
    }

    /// <summary>Called when a node is removed from its parent: the ancestors of its inclusive descendants change.</summary>
    public void OnRemoved(Node node)
    {
        for (Node? current = node; current is not null;)
        {
            current = current is Element element && _boundaries.Remove(element) ? current.GetNextInTreeOrder(node) : current.GetNextInTreeOrderSkippingChildren(node);
        }
    }
}
